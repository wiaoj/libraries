using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Runs at most one selected operation per active key, without caching results.</summary>
/// <remarks>
/// Keys must be immutable and cover all inputs that affect the operation or authorization.
/// Equality and hashing must be pure and nonblocking. The operation must return share-safe data.
/// Never await this executor's disposal or recursively await the same key inside its operation.
/// </remarks>
public sealed class CoalescingExecutor<TKey, TEndpoint, TResult> : ICoalescingExecutor<TKey, TResult>, IAsyncDisposable
    where TKey : notnull {
    private static readonly TimeSpan MaxTimerPeriod = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly Lock _gate = new();
    private readonly Dictionary<TKey, TaskCompletionSource<CoalescingResult<TResult>>> _active = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ILoadBalancer<TEndpoint> _loadBalancer;
    private readonly Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>> _operation;
    private readonly Func<TKey, LoadBalancingContext> _contextFactory;
    private readonly int _maxConcurrentKeys;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private bool _stopping;

    public CoalescingExecutor(ILoadBalancer<TEndpoint> loadBalancer,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation, int maxConcurrentKeys, TimeSpan timeout)
        : this(loadBalancer, operation, maxConcurrentKeys, timeout, TimeProvider.System, static _ => default) {
    }

    public CoalescingExecutor(ILoadBalancer<TEndpoint> loadBalancer,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation, int maxConcurrentKeys, TimeSpan timeout,
        Func<TKey, LoadBalancingContext> contextFactory)
        : this(loadBalancer, operation, maxConcurrentKeys, timeout, TimeProvider.System, contextFactory) {
    }

    internal CoalescingExecutor(ILoadBalancer<TEndpoint> loadBalancer,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation, int maxConcurrentKeys, TimeSpan timeout,
        TimeProvider timeProvider, Func<TKey, LoadBalancingContext> contextFactory)
        : this(loadBalancer, operation, maxConcurrentKeys, timeout, timeProvider, contextFactory, NullLogger.Instance) {
    }

    internal CoalescingExecutor(ILoadBalancer<TEndpoint> loadBalancer,
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation, int maxConcurrentKeys, TimeSpan timeout,
        TimeProvider timeProvider, Func<TKey, LoadBalancingContext> contextFactory, ILogger logger)
        : this(ValidateLoadBalancer(loadBalancer), AsLeaseOperation(operation), maxConcurrentKeys, timeout, timeProvider, contextFactory, logger) {
    }

    private CoalescingExecutor(ILoadBalancer<TEndpoint> loadBalancer,
        Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys, TimeSpan timeout,
        TimeProvider timeProvider, Func<TKey, LoadBalancingContext> contextFactory, ILogger logger) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(contextFactory);
        Preca.ThrowIfLessThan(maxConcurrentKeys, 1);
        Preca.ThrowIf(timeout < TimeSpan.FromMilliseconds(1) || timeout > MaxTimerPeriod,
            static () => new ArgumentOutOfRangeException(nameof(timeout), "The timeout must fit a positive timer delay."));

        _loadBalancer = loadBalancer;
        _operation = operation;
        _contextFactory = contextFactory;
        _maxConcurrentKeys = maxConcurrentKeys;
        _timeout = timeout;
        _clock = timeProvider;
        _logger = logger;
    }

    internal static CoalescingExecutor<TKey, TEndpoint, TResult> CreateWithLease(
        ILoadBalancer<TEndpoint> loadBalancer,
        Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>> operation,
        int maxConcurrentKeys, TimeSpan timeout,
        TimeProvider timeProvider, Func<TKey, LoadBalancingContext> contextFactory, ILogger logger) =>
        new(loadBalancer, operation, maxConcurrentKeys, timeout, timeProvider, contextFactory, logger);

    internal static Func<ILoadBalancerLease<TEndpoint>, TKey, CancellationToken, ValueTask<TResult>> AsLeaseOperation(
        Func<TEndpoint, TKey, CancellationToken, ValueTask<TResult>> operation) {
        Preca.ThrowIfNull(operation);
        return (lease, key, token) => operation(lease.Endpoint, key, token);
    }

    private static ILoadBalancer<TEndpoint> ValidateLoadBalancer(ILoadBalancer<TEndpoint> loadBalancer) {
        Preca.ThrowIfNull(loadBalancer);
        return loadBalancer;
    }

    /// <summary>
    /// Joins existing work even at capacity. Exceptions from the operation are shared; no work is retried automatically.
    /// </summary>
    public Task<CoalescingResult<TResult>> ExecuteAsync(TKey key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(key);
        if(cancellationToken.IsCancellationRequested) {
            LoadBalancingInstrumentation.CoalescingEvent(_logger, CoalescingTelemetryEvent.CallerCanceled);
            return Task.FromCanceled<CoalescingResult<TResult>>(cancellationToken);
        }

        TaskCompletionSource<CoalescingResult<TResult>>? completion;
        bool startsWork = false;
        using(_gate.EnterScope()) {
            ObjectDisposedException.ThrowIf(_stopping, this);
            if(!_active.TryGetValue(key, out completion) && _active.Count < _maxConcurrentKeys) {
                completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                _active.Add(key, completion);
                startsWork = true;
            }
        }

        if(completion is null) {
            LoadBalancingInstrumentation.CoalescingEvent(_logger, CoalescingTelemetryEvent.CapacityReached);
            return Task.FromResult(CoalescingResult<TResult>.CapacityReached);
        }

        Task<CoalescingResult<TResult>> waiting = completion.Task.WaitAsync(cancellationToken);
        if(startsWork)
            _ = RunAsync(key, completion);
        else
            LoadBalancingInstrumentation.CoalescingEvent(_logger, CoalescingTelemetryEvent.Joined);

        if(!ReferenceEquals(waiting, completion.Task) && cancellationToken.CanBeCanceled &&
            LoadBalancingInstrumentation.ObserveCoalescingCallers(_logger))
            _ = ObserveCallerAsync(waiting, cancellationToken);

        return waiting;
    }

    private async Task ObserveCallerAsync(Task<CoalescingResult<TResult>> waiting, CancellationToken callerToken) {
        try {
            await waiting.ConfigureAwait(false);
        } catch(OperationCanceledException error) when(callerToken.IsCancellationRequested && error.CancellationToken == callerToken) {
            LoadBalancingInstrumentation.CoalescingEvent(_logger, CoalescingTelemetryEvent.CallerCanceled);
        } catch(Exception) {
            // The original task is returned to the caller, which owns its outcome.
        }
    }

    private async Task RunAsync(TKey key, TaskCompletionSource<CoalescingResult<TResult>> completion) {
        CoalescingResult<TResult> result = default;
        Exception? failure = null;
        var activity = LoadBalancingInstrumentation.StartCoalescedWork();
        CoalescingTelemetryEvent outcome;
        CancellationToken shutdownToken = default;
        string? cancellationReason = null;
        try {
            LoadBalancingInstrumentation.CoalescingEvent(_logger, CoalescingTelemetryEvent.OwnerStarted);
            shutdownToken = _shutdown.Token;
            using CancellationTokenSource deadline = new(_timeout, _clock);
            try {
                result = await InvokeAsync(key, shutdownToken, deadline.Token, activity).ConfigureAwait(false);
                outcome = result.Status == CoalescingStatus.Succeeded ? CoalescingTelemetryEvent.Succeeded :
                    CoalescingTelemetryEvent.NoEligibleEndpoint;
            } catch(Exception) when(shutdownToken.IsCancellationRequested) {
                throw new OperationCanceledException(shutdownToken);
            } catch(Exception error) when(deadline.IsCancellationRequested) {
                failure = new TimeoutException("The coalesced operation exceeded its execution timeout.", error);
                outcome = CoalescingTelemetryEvent.TimedOut;
                cancellationReason = "deadline";
            }
        } catch(Exception error) {
            failure = error;
            if(error is OperationCanceledException) {
                bool shutdown = shutdownToken.IsCancellationRequested;
                outcome = shutdown ? CoalescingTelemetryEvent.Stopped : CoalescingTelemetryEvent.OperationCanceled;
                cancellationReason = shutdown ? "shutdown" : "operation";
            } else {
                outcome = CoalescingTelemetryEvent.Failed;
            }
        }

        bool drained;
        using(_gate.EnterScope()) {
            // Closing admission and publishing a result share this gate. The root
            // request is already marked even if CancelAsync's linked callbacks lag.
            if(_stopping) {
                failure = new OperationCanceledException(_shutdown.Token);
                outcome = CoalescingTelemetryEvent.Stopped;
                cancellationReason = "shutdown";
            }
            _active.Remove(key);
            // The dictionary and published outcome transition together. Asynchronous
            // continuations ensure no waiter code runs under this gate.
            if(failure is OperationCanceledException canceled)
                completion.TrySetCanceled(canceled.CancellationToken);
            else if(failure is not null) {
                completion.TrySetException(failure);
                // The shared fault is still returned to callers, but all may have
                // canceled their waits before it arrived.
                _ = completion.Task.Exception;
            } else {
                completion.TrySetResult(result);
            }
            drained = _stopping && _active.Count == 0;
        }

        LoadBalancingInstrumentation.CoalescingEvent(_logger, outcome, activity, cancellationReason);
        LoadBalancingInstrumentation.Stop(activity);

        if(drained)
            _drained.TrySetResult();
    }

    private async Task<CoalescingResult<TResult>> InvokeAsync(TKey key, CancellationToken shutdownToken,
        CancellationToken deadlineToken, System.Diagnostics.Activity? activity) {
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, deadlineToken);
        CancellationToken ownerToken = linked.Token;
        ownerToken.ThrowIfCancellationRequested();
        LoadBalancingInstrumentation.WorkPhase(activity, "context_factory");
        LoadBalancingContext context = _contextFactory(key);
        ownerToken.ThrowIfCancellationRequested();

        LoadBalancingInstrumentation.WorkPhase(activity, "acquire");
        if(!_loadBalancer.TryAcquire(in context, out ILoadBalancerLease<TEndpoint>? lease)) {
            ownerToken.ThrowIfCancellationRequested();
            return CoalescingResult<TResult>.NoEligibleEndpoint;
        }

        TResult value;
        using(lease) {
            ownerToken.ThrowIfCancellationRequested();
            LoadBalancingInstrumentation.WorkPhase(activity, "operation");
            value = await _operation(lease, key, ownerToken).ConfigureAwait(false);
        }
        ownerToken.ThrowIfCancellationRequested();
        return CoalescingResult<TResult>.Succeeded(value);
    }

    /// <summary>Stops admission, cancels owned operations, and waits for all leases to be released.</summary>
    public ValueTask DisposeAsync() {
        bool drained;
        Task cancellation;
        using(_gate.EnterScope()) {
            if(_stopping)
                return new ValueTask(_closed.Task);

            _stopping = true;
            drained = _active.Count == 0;
            // CancelAsync marks the root request synchronously and schedules callbacks
            // asynchronously. Start it before settlement can observe _stopping.
            try {
                cancellation = _shutdown.CancelAsync();
            } catch(Exception error) {
                cancellation = Task.FromException(error);
            }
        }

        if(drained)
            _drained.TrySetResult();
        _ = ShutdownAsync(cancellation);
        return new ValueTask(_closed.Task);
    }

    private async Task ShutdownAsync(Task cancellation) {
        Exception? failure = null;
        try {
            await cancellation.ConfigureAwait(false);
        } catch(Exception error) {
            failure = error;
        }

        await _drained.Task.ConfigureAwait(false);
        _shutdown.Dispose();
        if(failure is not null)
            _closed.TrySetException(failure);
        else
            _closed.TrySetResult();
    }
}
