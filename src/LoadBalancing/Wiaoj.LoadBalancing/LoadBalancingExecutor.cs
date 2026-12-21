using System.Collections.Immutable;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Runs one transport-independent operation through asynchronous admission, optionally retrying replay-safe work.</summary>
public sealed class LoadBalancingExecutor<TEndpoint> {
    private static readonly TimeSpan MaxTimerPeriod = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
    private readonly IAsyncLoadBalancer<TEndpoint> _loadBalancer;
    private readonly TimeProvider _clock;

    public LoadBalancingExecutor(IAsyncLoadBalancer<TEndpoint> loadBalancer, TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(loadBalancer);
        _loadBalancer = loadBalancer;
        _clock = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Starts at most one operation; admission and work share one total deadline.</summary>
    /// <remarks>
    /// Use this overload only for non-owning result values. The selector and work callbacks must return their awaitables
    /// promptly; synchronous prefixes cannot be preempted. Work must complete only when physical work settles.
    /// If a caller stops waiting, the executor still owns any acquired lease until the work and release settle.
    /// The host must keep its provider and callback resources alive until settlement; this is not a host drain API.
    /// Caller cancellation is distinct from the typed deadline result. Callback exceptions are not backend observations.
    /// </remarks>
    public ValueTask<LoadBalancingExecutionResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(context, attemptId, timeout, operation, cleanupAbandonedResult: null, retryPolicy: null, cancellationToken: cancellationToken);

    /// <summary>Runs one operation, retrying only results the policy marks as replay-safe.</summary>
    /// <remarks>
    /// Each attempt releases its lease before the backoff and selects again with the previously attempted endpoint
    /// excluded. A result whose replay safety is unknown or not replayable is returned without another attempt, even
    /// when the policy would otherwise accept it. Work exceptions and admission denials are not retried.
    /// The selector, operation and policy must return their awaitables promptly.
    /// </remarks>
    public ValueTask<LoadBalancingExecutionResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        LoadBalancingRetryPolicy<TResult> retryPolicy, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(retryPolicy);
        return ExecuteCoreAsync(context, attemptId, timeout, operation, cleanupAbandonedResult: null, retryPolicy: retryPolicy, cancellationToken: cancellationToken);
    }

    /// <summary>Runs one operation and explicitly cleans up a produced value not delivered to the caller.</summary>
    /// <remarks>
    /// A completed result transfers ownership to the caller instead. Provide a nonblocking cleanup callback; it receives
    /// no canceled token. If cleanup fails, its fault is counted without altering the original deadline, cancellation
    /// or release failure. A produced value still cannot represent physical work that outlives the operation callback.
    /// The selector, operation and cleanup must return their awaitables promptly.
    /// </remarks>
    public ValueTask<LoadBalancingExecutionResult<TResult>> ExecuteOwnedOnceAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<TResult, ValueTask> cleanupAbandonedResult, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(cleanupAbandonedResult);
        return ExecuteCoreAsync(context, attemptId, timeout, operation, cleanupAbandonedResult, retryPolicy: null, cancellationToken: cancellationToken);
    }

    /// <summary>Runs one operation with retry and cleans up every produced value not delivered to the caller.</summary>
    /// <remarks>
    /// A value from a retried attempt is cleaned up before the backoff. The final completed value transfers to the
    /// caller. The same replay-safety, release and deadline rules as the non-owning retry overload apply.
    /// </remarks>
    public ValueTask<LoadBalancingExecutionResult<TResult>> ExecuteOwnedOnceAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<TResult, ValueTask> cleanupAbandonedResult, LoadBalancingRetryPolicy<TResult> retryPolicy,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(cleanupAbandonedResult);
        Preca.ThrowIfNull(retryPolicy);
        return ExecuteCoreAsync(context, attemptId, timeout, operation, cleanupAbandonedResult, retryPolicy: retryPolicy, cancellationToken: cancellationToken);
    }

    /// <summary>Checks one logical admission before selecting an endpoint, under the same deadline.</summary>
    /// <remarks>
    /// Non-owning values only. Admission and work must return their awaitables promptly; synchronous prefixes cannot
    /// be interrupted. The host must keep callback and provider resources alive until settlement. A logical grant
    /// carries no permit, and any committed charge remains spent.
    /// </remarks>
    public async ValueTask<LogicalLoadBalancingResult<TResult, TRejection>> ExecuteOnceWithLogicalAdmissionAsync<TResult, TRejection>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<CancellationToken, ValueTask<LogicalAdmissionDecision<TRejection>>> admit,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(admit);
        ValidateExecution(attemptId, operation, timeout);
        return await ExecuteWithinBudgetAsync<LogicalLoadBalancingResult<TResult, TRejection>>(timeout, RunAsync,
            LoadBalancingExecutionResult<TResult>.DeadlineExceeded, cancellationToken).ConfigureAwait(false);

        async Task<LogicalLoadBalancingResult<TResult, TRejection>> RunAsync(ExecutionBudget budget) {
            budget.ThrowIfStopped();
            var admission = await admit(budget.WorkToken).ConfigureAwait(false);
            budget.ThrowIfStopped();
            if(admission is LogicalAdmissionRejected<TRejection> rejection)
                return rejection;
            if(admission is not LogicalAdmissionAllowed)
                throw new InvalidOperationException("Logical admission did not return a decision.");

            return await RunOwnedAsync(context, attemptId, operation, cleanupAbandonedResult: null,
                retryPolicy: null, budget: budget).ConfigureAwait(false);
        }
    }

    // Optional adapters may check a non-owning policy on the actual lease before any work starts.
    internal async ValueTask<TOutcome> ExecuteOnceWithEndpointCheckAsync<TResult, TRejection, TOutcome>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<EndpointId, CancellationToken, ValueTask<EndpointCheckDecision<TRejection>>> check,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<LoadBalancingExecutionResult<TResult>, TOutcome> executionOutcome,
        Func<EndpointId, TRejection, TOutcome> rejectedOutcome,
        CancellationToken cancellationToken, LogicalExecutionCheck<TRejection, TOutcome>? logical = null) {
        ValidateExecution(attemptId, operation, timeout);
        return await ExecuteWithinBudgetAsync(timeout, RunAsync,
            executionOutcome(LoadBalancingExecutionResult<TResult>.DeadlineExceeded), cancellationToken).ConfigureAwait(false);

        async Task<TOutcome> RunAsync(ExecutionBudget budget) {
            budget.ThrowIfStopped();
            if(logical is { } configured) {
                var logicalAdmission = await configured.Check(budget.WorkToken).ConfigureAwait(false);
                budget.ThrowIfStopped();
                if(logicalAdmission is LogicalAdmissionRejected<TRejection> rejected)
                    return configured.RejectedOutcome(rejected.Reason);
                if(logicalAdmission is not LogicalAdmissionAllowed)
                    throw new InvalidOperationException("Logical admission did not return a decision.");
            }

            var admission = await _loadBalancer.AcquireAsync(context, attemptId, budget.WorkToken).ConfigureAwait(false);
            if(admission is EndpointLeaseRejected refused) {
                budget.ThrowIfStopped();
                return executionOutcome(LoadBalancingExecutionResult<TResult>.Denied(refused.Reason));
            }
            if(admission is not EndpointLeaseGranted<TEndpoint> granted)
                throw new InvalidOperationException("The selector did not return an admission decision.");

            var lease = granted.Lease;
            EndpointId endpointId;
            EndpointCheckDecision<TRejection> decision;
            try {
                budget.ThrowIfStopped();
                endpointId = lease.EndpointId;
                decision = await check(endpointId, budget.WorkToken).ConfigureAwait(false);
                budget.ThrowIfStopped();
                if(decision is not (EndpointCheckAllowed or EndpointCheckRejected<TRejection>))
                    throw new InvalidOperationException("Endpoint policy did not return a decision.");
            } catch {
                await ReleaseAfterRejectionOrFailureAsync(lease).ConfigureAwait(false);
                throw;
            }

            if(decision is EndpointCheckRejected<TRejection> rejection) {
                await ReleaseAfterRejectionOrFailureAsync(lease).ConfigureAwait(false);
                return rejectedOutcome(endpointId, rejection.Reason);
            }

            return executionOutcome(await RunGrantedAsync(lease, operation, cleanupAbandonedResult: null, budget)
                .ConfigureAwait(false));
        }
    }

    private async ValueTask<LoadBalancingExecutionResult<TResult>> ExecuteCoreAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<TResult, ValueTask>? cleanupAbandonedResult, LoadBalancingRetryPolicy<TResult>? retryPolicy,
        CancellationToken cancellationToken) {
        Preca.ThrowIfNull(attemptId);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIf(timeout < TimeSpan.FromMilliseconds(1) || timeout > MaxTimerPeriod,
            static () => new ArgumentOutOfRangeException(nameof(timeout), "The timeout must fit a positive timer delay."));
        cancellationToken.ThrowIfCancellationRequested();
        var budget = new ExecutionBudget(timeout, _clock, cancellationToken);
        Task<LoadBalancingExecutionResult<TResult>> owner = RunOwnedAsync(context, attemptId, operation,
            cleanupAbandonedResult, budget, retryPolicy);
        await Task.WhenAny(owner, budget.Stopped).ConfigureAwait(false);

        if(!budget.IsStopped) {
            try {
                return await owner.ConfigureAwait(false);
            } finally {
                _ = budget.FinishAsync();
            }
        }

        _ = ObserveDetachedAsync(owner, budget, cleanupAbandonedResult);
        cancellationToken.ThrowIfCancellationRequested();
        return LoadBalancingExecutionResult<TResult>.DeadlineExceeded;
    }

    private static void ValidateExecution<TResult>(LoadBalancingAttemptId attemptId,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation, TimeSpan timeout) {
        Preca.ThrowIfNull(attemptId);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIf(timeout < TimeSpan.FromMilliseconds(1) || timeout > MaxTimerPeriod,
            static () => new ArgumentOutOfRangeException(nameof(timeout), "The timeout must fit a positive timer delay."));
    }

    private async ValueTask<TOutcome> ExecuteWithinBudgetAsync<TOutcome>(TimeSpan timeout,
        Func<ExecutionBudget, Task<TOutcome>> run, TOutcome expired,
        CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        var budget = new ExecutionBudget(timeout, _clock, cancellationToken);
        Task<TOutcome> owner = run(budget);
        await Task.WhenAny(owner, budget.Stopped).ConfigureAwait(false);

        if(!budget.IsStopped) {
            try {
                return await owner.ConfigureAwait(false);
            } finally {
                _ = budget.FinishAsync();
            }
        }

        _ = ObserveDetachedAsync<TOutcome, object>(owner, budget);
        cancellationToken.ThrowIfCancellationRequested();
        return expired;
    }

    private async Task<LoadBalancingExecutionResult<TResult>> RunOwnedAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<TResult, ValueTask>? cleanupAbandonedResult, ExecutionBudget budget,
        LoadBalancingRetryPolicy<TResult>? retryPolicy) {
        ImmutableHashSet<EndpointId>? excluded = context.Excluded;
        int attempt = 0;
        while(true) {
            budget.ThrowIfStopped();
            attempt++;
            var attemptContext = attempt == 1 ? context : context with { Excluded = excluded };
            var admission = await _loadBalancer.AcquireAsync(attemptContext, AttemptIdFor(attemptId, attempt),
                budget.WorkToken).ConfigureAwait(false);
            if(admission is EndpointLeaseRejected rejected) {
                budget.ThrowIfStopped();
                return LoadBalancingExecutionResult<TResult>.Denied(rejected.Reason);
            }
            if(admission is not EndpointLeaseGranted<TEndpoint> granted)
                throw new InvalidOperationException("The selector did not return an admission decision.");

            var lease = granted.Lease;
            var endpointId = lease.EndpointId;
            var outcome = await RunGrantedWorkAsync(lease, operation, cleanupAbandonedResult, budget)
                .ConfigureAwait(false);
            if(retryPolicy is null)
                return LoadBalancingExecutionResult<TResult>.Completed(outcome.Value);
            bool retry;
            try {
                retry = retryPolicy.ShouldRetry(outcome, attempt);
            } catch {
                // A throwing application predicate must not abandon the produced value.
                await CleanupAbandonedAsync(outcome.Value, cleanupAbandonedResult).ConfigureAwait(false);
                throw;
            }
            if(!retry)
                return LoadBalancingExecutionResult<TResult>.Completed(outcome.Value);

            // The lease is already released. Owned values from a discarded attempt are cleaned before backoff.
            await CleanupAbandonedAsync(outcome.Value, cleanupAbandonedResult).ConfigureAwait(false);
            excluded = (excluded ?? ImmutableHashSet<EndpointId>.Empty).Add(endpointId);
            budget.ThrowIfStopped();
            await Task.Delay(retryPolicy.Delay, _clock, budget.WorkToken).ConfigureAwait(false);
            budget.ThrowIfStopped();
        }
    }

    private static LoadBalancingAttemptId AttemptIdFor(LoadBalancingAttemptId attemptId, int attempt) =>
        attempt == 1 ? attemptId : new LoadBalancingAttemptId($"{attemptId.Value}#{attempt}");

    private static async ValueTask<LoadBalancingWorkResult<TResult>> RunGrantedWorkAsync<TResult>(
        IAsyncLoadBalancerLease<TEndpoint> lease,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<TResult, ValueTask>? cleanupAbandonedResult, ExecutionBudget budget) {
        LoadBalancingWorkResult<TResult> outcome;
        try {
            // Even a noncooperating selector that grants after the deadline cannot start work late.
            budget.ThrowIfStopped();
            outcome = await operation(lease.Endpoint, budget.WorkToken).ConfigureAwait(false);
            if(outcome.Observation is { } observation && lease is IEndpointObservation observer) {
                try {
                    observer.TryRecord(observation);
                } catch(Exception) {
                    LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.Observation);
                }
            }
        } catch {
            await ReleaseAfterRejectionOrFailureAsync(lease).ConfigureAwait(false);
            throw;
        }

        try {
            await lease.DisposeAsync().ConfigureAwait(false);
        } catch {
            // Disposal faults prevent transfer to either the waiter or the detached result observer.
            await CleanupAbandonedAsync(outcome.Value, cleanupAbandonedResult).ConfigureAwait(false);
            throw;
        }
        return outcome;
    }

    private static async ValueTask<LoadBalancingExecutionResult<TResult>> RunGrantedAsync<TResult>(
        IAsyncLoadBalancerLease<TEndpoint> lease,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        Func<TResult, ValueTask>? cleanupAbandonedResult, ExecutionBudget budget) {
        var outcome = await RunGrantedWorkAsync(lease, operation, cleanupAbandonedResult, budget).ConfigureAwait(false);
        return LoadBalancingExecutionResult<TResult>.Completed(outcome.Value);
    }

    private static async ValueTask ReleaseAfterRejectionOrFailureAsync(IAsyncLoadBalancerLease<TEndpoint> lease) {
        try {
            await lease.DisposeAsync().ConfigureAwait(false);
        } catch(Exception) {
            LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.RejectedOrFailedRelease);
        }
    }

    private static async Task ObserveDetachedAsync<TOutcome, TResult>(Task<TOutcome> owner,
        ExecutionBudget budget, Func<TResult, ValueTask>? cleanupAbandonedResult = null) {
        try {
            // Force an asynchronous handoff even when owner already completed. An abandoned
            // result's cleanup cannot hold the caller's stopped-wait continuation.
            var result = await owner.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            if(cleanupAbandonedResult is not null && result is LoadBalancingExecutionResult<TResult> { Status: LoadBalancingExecutionStatus.Completed } completed)
                await CleanupAbandonedAsync(completed.Value, cleanupAbandonedResult).ConfigureAwait(false);
        } catch(OperationCanceledException) when(budget.IsStopped) {
            // The caller has already received the cancellation/deadline outcome.
        } catch(Exception) {
            LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.DetachedOwner);
        } finally {
            await budget.FinishAsync().ConfigureAwait(false);
        }
    }

    private static async ValueTask CleanupAbandonedAsync<TResult>(TResult value, Func<TResult, ValueTask>? cleanup) {
        if(cleanup is null)
            return;
        try {
            await cleanup(value).ConfigureAwait(false);
        } catch(Exception) {
            LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.AbandonedResultCleanup);
        }
    }
}
