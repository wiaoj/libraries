namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>Runs one operation through endpoint admission, an optional circuit and optional work pipeline.</summary>
public interface ILoadBalancingResilientExecutor<TEndpoint> {
    /// <summary>
    /// Selects one endpoint, admits it through the configured circuit, then runs at most one operation.
    /// </summary>
    /// <remarks>
    /// The endpoint lease is released on every path. A circuit refusal is returned as a typed result, not
    /// as a backend failure. The executor adds no retry, hedge, coalescing or fallback write of its own. A
    /// pool-level pipeline may add them: its retries wrap the attempts, so each attempt releases its lease
    /// before backoff and the next attempt selects an endpoint again.
    /// </remarks>
    ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default);
}
