using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Resilience.DependencyInjection;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>
/// Composes load-balancing admission with Resilience circuit admission and an optional work pipeline.
/// </summary>
/// <remarks>
/// <para>
/// The circuit owns endpoint admission and recovery for its scope. The pool's passive health still owns
/// cooldown, and receives each attempt's real observation exactly once through that attempt's lease. A
/// circuit refusal is never converted into a backend failure, so the same event cannot punish both layers.
/// </para>
/// <para>
/// <see cref="ICircuitBreaker.GetStateAsync"/> is read only as a hint before the final
/// <see cref="ICircuitBreaker.TryAcquireAsync"/> decision. A half-open probe is therefore still possible.
/// </para>
/// <para>
/// Caller cancellation, quota refusal, capacity pressure, readiness exclusion and provider outage do not
/// call <see cref="ICircuitBreaker.OnFailureAsync"/>. Only an explicit
/// <see cref="EndpointObservation.BackendFailure"/> from the operation does.
/// </para>
/// <para>
/// A bound pipeline (pool-level, or an endpoint override resolved from an advisory preview) wraps the
/// attempts, not one endpoint lease: a retry releases its lease before backoff and the next attempt
/// selects an endpoint again, excluding the endpoints already tried.
/// </para>
/// <para>
/// An attempt detached by an inner timeout throws <see cref="CircuitAttemptSettledException"/> so the
/// built-in retry strategies cannot claim a second lease; the caller receives a deadline result.
/// </para>
/// </remarks>
public sealed class LoadBalancingResilienceExecutor<TEndpoint> : ILoadBalancingResilientExecutor<TEndpoint> {
    private readonly LoadBalancingExecutor<TEndpoint> _executor;
    private readonly ILoadBalancer<TEndpoint> _selector;
    private readonly Func<EndpointId, ResiliencePolicyBinding?> _resolve;
    private readonly IServiceProvider? _provider;
    private readonly ILoadBalancerDiagnostics<TEndpoint>? _diagnostics;
    private readonly IEndpointPool<TEndpoint>? _pool;
    private readonly bool _mayHaveEndpointOverrides;
    private readonly string _poolScope;
    private readonly TimeProvider _clock;

    /// <summary>Creates an executor over one selector with explicit pool identity, circuit and optional pipeline.</summary>
    public LoadBalancingResilienceExecutor(
        ILoadBalancer<TEndpoint> loadBalancer,
        LoadBalancingPoolId poolId,
        ICircuitBreaker circuitBreaker,
        IResiliencePipeline? pipeline = null,
        TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(poolId);
        Preca.ThrowIfNull(circuitBreaker);

        ResiliencePolicyBinding binding = new(
            LoadBalancingResilienceScope.ForPoolId(poolId),
            pipeline is null ? null : _ => pipeline,
            _ => circuitBreaker);
        _resolve = _ => binding;
        _selector = loadBalancer;
        _diagnostics = loadBalancer as ILoadBalancerDiagnostics<TEndpoint>;
        _pool = null; // No endpoint-specific bindings on the direct path, so nothing to pin.
        _mayHaveEndpointOverrides = false;
        _poolScope = binding.ScopePrefix;
        _clock = timeProvider ?? TimeProvider.System;
        _executor = new(new SynchronousAsyncLoadBalancer<TEndpoint>(loadBalancer), _clock);
    }

    internal LoadBalancingResilienceExecutor(
        ILoadBalancer<TEndpoint> loadBalancer,
        LoadBalancingResilienceRegistry<TEndpoint> registry,
        object? serviceKey,
        IServiceProvider provider,
        TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(loadBalancer);
        Preca.ThrowIfNull(registry);
        Preca.ThrowIfNull(provider);

        _provider = provider;
        _selector = loadBalancer;
        _resolve = endpointId => registry.Get(serviceKey).Resolve(endpointId);
        _diagnostics = serviceKey is null
            ? provider.GetService<ILoadBalancerDiagnostics<TEndpoint>>()
            : provider.GetKeyedService<ILoadBalancerDiagnostics<TEndpoint>>(serviceKey);
        _pool = serviceKey is null
            ? provider.GetService<IEndpointPool<TEndpoint>>()
            : provider.GetKeyedService<IEndpointPool<TEndpoint>>(serviceKey);
        _mayHaveEndpointOverrides = registry.Get(serviceKey).HasEndpointPipelineOverrides;
        _poolScope = LoadBalancingResilienceScope.ForServiceKey(serviceKey);
        _clock = timeProvider ?? provider.GetService<TimeProvider>() ?? TimeProvider.System;
        _executor = new(new SynchronousAsyncLoadBalancer<TEndpoint>(loadBalancer), _clock);
    }

    /// <summary>Runs one endpoint admission, circuit check and operation under one deadline.</summary>
    /// <remarks>
    /// The operation returns an explicit observation; only that observation can report a backend fault.
    /// Every attempt's endpoint lease is released on completion, refusal, failure, cancellation and
    /// deadline expiry, before any pipeline backoff.
    /// </remarks>
    public ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        if(timeout < TimeSpan.FromMilliseconds(1) || timeout.TotalMilliseconds > uint.MaxValue - 1) {
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must fit a positive timer delay.");
        }

        return ExecuteUnderPipelineAsync(context, attemptId, timeout, operation, cancellationToken);
    }

    private async ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteUnderPipelineAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken) {
        // The deadline starts before policy resolution so a slow factory is charged to it. The
        // synchronous prefix of resolution still cannot be preempted, as the deadline docs say.
        long started = this._clock.GetTimestamp();
        try {
            // The same wait-with-deadline pattern as ResiliencePipelineDeadlineExtensions: the caller
            // stops waiting at the deadline instead of awaiting a non-cooperating pipeline forever.
            return await ResiliencePipeline.Empty.ExecuteWithinAsync(
                this._poolScope,
                stageToken => this.RunUnderDeadlineAsync(context, attemptId, started, timeout, operation, stageToken),
                timeout,
                this._clock,
                cancellationToken).ConfigureAwait(false);
        } catch(TimeoutException) {
            return LoadBalancingResilienceResult<TResult>.FromExecution(LoadBalancingExecutionResult<TResult>.DeadlineExceeded);
        } catch(CircuitAttemptSettledException) {
            return LoadBalancingResilienceResult<TResult>.FromExecution(LoadBalancingExecutionResult<TResult>.DeadlineExceeded);
        }
    }

    private ValueTask<LoadBalancingResilienceResult<TResult>> RunUnderDeadlineAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        long started,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken stageToken) {
        PipelineChoice? choice = this.ResolvePipeline(context);
        if(choice is null) {
            TimeSpan remaining = this.Remaining(started, timeout);
            return remaining < TimeSpan.FromMilliseconds(1)
                ? ValueTask.FromResult(
                    LoadBalancingResilienceResult<TResult>.FromExecution(LoadBalancingExecutionResult<TResult>.DeadlineExceeded))
                : this.ExecuteAttemptAsync(context, attemptId, remaining, operation, attempted: null, stageToken);
        }

        return this.RunChosenPipelineAsync(context, attemptId, started, timeout, operation, choice.Value, stageToken);
    }

    private PipelineChoice? ResolvePipeline(LoadBalancingContext context) {
        if(this._mayHaveEndpointOverrides && (this.PreviewEndpoint(context) ?? this.ProbeEndpoint(context)) is { } endpointId) {
            ResiliencePolicyBinding? endpointBinding = this._resolve(endpointId);
            if(endpointBinding is { PipelineIsEndpointOverride: true, CreatePipeline: { } endpointFactory }) {
                // Pin the first attempt to the endpoint whose override was resolved, so the pipeline
                // key and the circuit/passive accounting describe the same endpoint.
                return new(endpointFactory(this._provider!), endpointBinding.KeyFor(endpointId), endpointId);
            }
        }

        ResiliencePolicyBinding? poolBinding = this._resolve(default);
        return poolBinding?.CreatePipeline is { } poolFactory
            ? new(poolFactory(this._provider!), this._poolScope)
            : null;
    }

    private EndpointId? PreviewEndpoint(LoadBalancingContext context) {
        if(this._diagnostics is null) {
            return null;
        }

        LoadBalancingDecision decision = this._diagnostics.Preview(in context);
        return decision.Reason == LoadBalancingDecisionReason.Selected ? decision.SelectedEndpointId : null;
    }

    // Fallback for policies without preview: reserve one endpoint, remember its id, and return the lease
    // at once. No circuit is consulted and no observation is recorded.
    private EndpointId? ProbeEndpoint(LoadBalancingContext context) {
        if(!this._selector.TryAcquire(in context, out ILoadBalancerLease<TEndpoint>? lease)) {
            return null;
        }

        try {
            return lease.EndpointId;
        } finally {
            lease.Dispose();
        }
    }

    private ValueTask<LoadBalancingResilienceResult<TResult>> RunChosenPipelineAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        long started,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        PipelineChoice choice,
        CancellationToken stageToken) {
        HashSet<EndpointId> attempted = [];
        bool firstAttempt = true;
        int activeCallbacks = 0;
        ExceptionDispatchInfo? lastFailure = null;

        return choice.Pipeline.ExecuteAsync(choice.Key, async attemptToken => {
            // One attempt at a time: the exclusion set and the pin below are not concurrent structures.
            if(Interlocked.Increment(ref activeCallbacks) != 1) {
                Interlocked.Decrement(ref activeCallbacks);
                throw new InvalidOperationException(
                    "A bound Resilience pipeline must invoke its attempts sequentially; concurrent attempts are not supported.");
            }

            try {
                // Re-read the deadline per attempt: a retry may have spent time in backoff.
                TimeSpan remaining = this.Remaining(started, timeout);
                if(remaining < TimeSpan.FromMilliseconds(1)) {
                    lastFailure = null;
                    return LoadBalancingResilienceResult<TResult>.FromExecution(LoadBalancingExecutionResult<TResult>.DeadlineExceeded);
                }

                LoadBalancingContext attemptContext;
                if(firstAttempt) {
                    firstAttempt = false;
                    attemptContext = this.PinnedContext(context, choice.PinnedFirstAttempt);
                } else {
                    attemptContext = attempted.Count == 0
                        ? context
                        : context with {
                            Excluded = (context.Excluded ?? ImmutableHashSet<EndpointId>.Empty).Union(attempted)
                        };
                }

                try {
                    LoadBalancingResilienceResult<TResult> result = await this.RunAttemptSafelyAsync(
                        attemptContext, attemptId, remaining, operation, attempted, attemptToken, stageToken).ConfigureAwait(false);
                    // A refusal or route exhaustion is returned as a normal result. Without this, the
                    // retry engine would treat it as a successful callback and swallow the exception it
                    // retried. A deadline result is the one terminal value that may replace it.
                    bool exhausted = result.IsCircuitDenied
                        || (result.IsExecution && result.Execution.Status is not (
                            LoadBalancingExecutionStatus.Completed or LoadBalancingExecutionStatus.DeadlineExceeded));
                    if(lastFailure is not null && exhausted) {
                        lastFailure.Throw();
                    }

                    lastFailure = null;
                    return result;
                } catch(Exception error) {
                    lastFailure = ExceptionDispatchInfo.Capture(error);
                    throw;
                }
            } finally {
                Interlocked.Decrement(ref activeCallbacks);
            }
        }, stageToken);
    }

    // Forces the first attempt onto the endpoint whose override was resolved. The probe already
    // advanced the selector, so without this pin the pipeline key and the attempted endpoint differ.
    private LoadBalancingContext PinnedContext(LoadBalancingContext context, EndpointId? pinned) {
        if(pinned is not { } endpoint || this._pool is null) {
            return context;
        }

        ImmutableHashSet<EndpointId> others = [.. this._pool.Endpoints.Select(static state => state.Id).Where(id => id != endpoint)];
        return others.IsEmpty
            ? context
            : context with { Excluded = (context.Excluded ?? ImmutableHashSet<EndpointId>.Empty).Union(others) };
    }

    // An inner layer (for example a timeout) can cancel the attempt token while its work is still
    // running and the LB executor has detached that work. A distinguished non-retryable exception
    // keeps the built-in retry strategies from acquiring a second endpoint lease.
    private async ValueTask<LoadBalancingResilienceResult<TResult>> RunAttemptSafelyAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        HashSet<EndpointId> attempted,
        CancellationToken attemptToken,
        CancellationToken stageToken) {
        try {
            return await this.ExecuteAttemptAsync(context, attemptId, timeout, operation, attempted, attemptToken)
                .ConfigureAwait(false);
        } catch(OperationCanceledException) when(attemptToken.IsCancellationRequested && !stageToken.IsCancellationRequested) {
            throw new CircuitAttemptSettledException(
                "The circuit attempt was settled by an inner cancellation; its detached work must not be retried.");
        }
    }

    private TimeSpan Remaining(long started, TimeSpan timeout) {
        TimeSpan remaining = timeout - this._clock.GetElapsedTime(started);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    private async ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteAttemptAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        HashSet<EndpointId>? attempted,
        CancellationToken cancellationToken) {
        // These are per-attempt closures, never shared by concurrent attempts.
        EndpointId selected = default;
        bool hasSelection = false;
        CircuitProbeLease claimedProbe = default;
        // Written by the attempt and read by the cancellation continuation, possibly on another
        // thread: every cross-continuation flag is volatile-published after its payload.
        int hasClaimedProbe = 0;
        int workStarted = 0;
        int workSettled = 0;
        TaskCompletionSource workSettledSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        try {
            return await this._executor.ExecuteOnceWithEndpointCheckAsync<TResult, CircuitRejection, LoadBalancingResilienceResult<TResult>>(
                context,
                attemptId,
                timeout,
                CheckAsync,
                RunAsync,
                static execution => LoadBalancingResilienceResult<TResult>.FromExecution(execution),
                static (endpoint, rejection) => LoadBalancingResilienceResult<TResult>.CircuitDenied(
                    new(endpoint, rejection.State, rejection.RetryAfter)),
                cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(Volatile.Read(ref hasClaimedProbe) != 0) {
            // The work either never started or has settled: no probe can still be running.
            // A detached attempt (started but not settled) releases its probe once it settles.
            if(Volatile.Read(ref workStarted) == 0 || Volatile.Read(ref workSettled) != 0) {
                await claimedProbe.ReleaseAsync().ConfigureAwait(false);
            } else {
                _ = ReleaseWhenSettledAsync(claimedProbe, workSettledSignal.Task);
            }

            throw;
        }

        async ValueTask<EndpointCheckDecision<CircuitRejection>> CheckAsync(EndpointId endpointId, CancellationToken token) {
            // The endpoint was admitted by the pool, so a later retry must not pick it again.
            attempted?.Add(endpointId);
            ResiliencePolicyBinding? binding = this._resolve(endpointId);
            if(binding?.CreateCircuit is { } createCircuit) {
                ICircuitBreaker circuit = createCircuit(this._provider!);
                string key = binding.KeyFor(endpointId);
                // Advisory only: a stale Closed hint cannot bypass the final decision, and a stale Open
                // hint cannot suppress a legitimate half-open probe.
                _ = await circuit.GetStateAsync(key, token).ConfigureAwait(false);
                claimedProbe = await circuit.TryAcquireProbeAsync(key, token).ConfigureAwait(false);
                Volatile.Write(ref hasClaimedProbe, 1);
                CircuitExecutionDecision decision = claimedProbe.Decision;
                if(!decision.IsAllowed)
                    return new EndpointCheckRejected<CircuitRejection>(new(decision.State, decision.RetryAfter));
            }

            selected = endpointId;
            hasSelection = true;
            return new EndpointCheckAllowed();
        }

        async ValueTask<LoadBalancingWorkResult<TResult>> RunAsync(TEndpoint endpoint, CancellationToken token) {
            if(!hasSelection)
                throw new InvalidOperationException("The endpoint check did not complete before work started.");

            Volatile.Write(ref workStarted, 1);
            try {
                EndpointId endpointId = selected;
                ResiliencePolicyBinding? binding = this._resolve(endpointId);
                string key = binding?.KeyFor(endpointId) ?? endpointId.Value;

                // Cancellation and unclassified exceptions propagate: only an explicit observation
                // reports a backend fault, so nothing here is recorded as one.
                LoadBalancingWorkResult<TResult> outcome = await operation(endpoint, token).ConfigureAwait(false);

                if(binding?.CreateCircuit is { } resolveCircuit) {
                    ICircuitBreaker circuit = resolveCircuit(this._provider!);
                    if(outcome.Observation == EndpointObservation.BackendFailure)
                        await RecordAsync(circuit, key, succeeded: false).ConfigureAwait(false);
                    else if(outcome.Observation == EndpointObservation.Responded)
                        await RecordAsync(circuit, key, succeeded: true).ConfigureAwait(false);
                }

                return outcome;
            } finally {
                Volatile.Write(ref workSettled, 1);
                workSettledSignal.TrySetResult();
            }
        }
    }

    // The owner comparison in the release makes this safe even if a newer probe replaced this one.
    private static async Task ReleaseWhenSettledAsync(CircuitProbeLease probe, Task settled) {
        try {
            await settled.ConfigureAwait(false);
            await probe.ReleaseAsync().ConfigureAwait(false);
        } catch {
            // A failed release is bounded by the probe lease expiry.
        }
    }

    private static async ValueTask RecordAsync(ICircuitBreaker circuit, string key, bool succeeded) {
        try {
            if(succeeded)
                await circuit.OnSuccessAsync(key, CancellationToken.None).ConfigureAwait(false);
            else
                await circuit.OnFailureAsync(key, CancellationToken.None).ConfigureAwait(false);
        } catch(Exception) {
            // Bookkeeping never replaces the operation's own outcome.
        }
    }

    private readonly record struct PipelineChoice(IResiliencePipeline Pipeline, string Key, EndpointId? PinnedFirstAttempt = null);
    private readonly record struct CircuitRejection(CircuitState State, TimeSpan? RetryAfter);
}
