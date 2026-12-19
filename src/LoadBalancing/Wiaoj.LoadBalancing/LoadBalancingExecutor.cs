using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Runs one transport-independent operation through asynchronous admission, without retries.</summary>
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
    /// The asynchronous callback must return its awaitable promptly and complete only when physical work settles.
    /// If a caller stops waiting, the executor still owns any acquired lease until the work and release settle.
    /// The host must keep its provider and callback resources alive until settlement; this is not a host drain API.
    /// Caller cancellation is distinct from the typed deadline result. Callback exceptions are not backend observations.
    /// </remarks>
    public async ValueTask<LoadBalancingExecutionResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(attemptId);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIf(timeout < TimeSpan.FromMilliseconds(1) || timeout > MaxTimerPeriod,
            static () => new ArgumentOutOfRangeException(nameof(timeout), "The timeout must fit a positive timer delay."));
        cancellationToken.ThrowIfCancellationRequested();
        var budget = new ExecutionBudget(timeout, _clock, cancellationToken);
        Task<LoadBalancingExecutionResult<TResult>> owner = RunOwnedAsync(context, attemptId, operation, budget);
        await Task.WhenAny(owner, budget.Stopped).ConfigureAwait(false);

        if(!budget.IsStopped) {
            try {
                return await owner.ConfigureAwait(false);
            } finally {
                _ = budget.FinishAsync();
            }
        }

        _ = ObserveDetachedAsync(owner, budget);
        cancellationToken.ThrowIfCancellationRequested();
        return LoadBalancingExecutionResult<TResult>.DeadlineExceeded;
    }

    private async Task<LoadBalancingExecutionResult<TResult>> RunOwnedAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation, ExecutionBudget budget) {
        budget.ThrowIfStopped();
        var admission = await _loadBalancer.AcquireAsync(context, attemptId, budget.WorkToken).ConfigureAwait(false);
        if(!admission.TryGetLease(out var lease)) {
            budget.ThrowIfStopped();
            return LoadBalancingExecutionResult<TResult>.Denied(admission.Status);
        }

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
            try {
                await lease.DisposeAsync().ConfigureAwait(false);
            } catch(Exception) {
                LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.RejectedOrFailedRelease);
            }
            throw;
        }

        await lease.DisposeAsync().ConfigureAwait(false);
        return LoadBalancingExecutionResult<TResult>.Completed(outcome.Value);
    }

    private static async Task ObserveDetachedAsync(Task owner, ExecutionBudget budget) {
        try {
            await owner.ConfigureAwait(false);
        } catch(OperationCanceledException) when(budget.IsStopped) {
            // The caller has already received the cancellation/deadline outcome.
        } catch(Exception) {
            LoadBalancingInstrumentation.ExecutionFault(ExecutionFaultPhase.DetachedOwner);
        } finally {
            await budget.FinishAsync().ConfigureAwait(false);
        }
    }
}
