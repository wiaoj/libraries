namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>Runs one operation through endpoint admission, an optional circuit and optional work pipeline.</summary>
public interface ILoadBalancingResilientExecutor<TEndpoint> {
    /// <summary>
    /// Runs one logical operation under one deadline, with one endpoint admission per attempt.
    /// </summary>
    /// <remarks>
    /// Each attempt selects an endpoint, admits it through the configured circuit, runs the operation and
    /// records its observation, then releases the lease before any backoff. Tried endpoints are excluded
    /// from later attempts. A circuit refusal is returned as a typed result, not as a backend failure.
    /// The executor adds no retry, hedge, coalescing or fallback write of its own. A bound pipeline (pool
    /// level or endpoint override) may add retries; attempts are invoked sequentially, and a pipeline that
    /// invokes them concurrently is rejected.
    /// </remarks>
    ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default);
}
