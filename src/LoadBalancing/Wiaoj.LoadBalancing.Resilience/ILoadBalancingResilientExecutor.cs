namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>Runs one operation through endpoint admission, an optional circuit and optional work pipeline.</summary>
public interface ILoadBalancingResilientExecutor<TEndpoint> {
    /// <summary>
    /// Selects one endpoint, admits it through the configured circuit, then runs at most one operation.
    /// </summary>
    /// <remarks>
    /// The endpoint lease is released on every path. A circuit refusal is returned as a typed result, not
    /// as a backend failure. This method never retries, reselects, hedges, coalesces or performs a fallback
    /// write of its own.
    /// </remarks>
    ValueTask<LoadBalancingResilienceResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context,
        LoadBalancingAttemptId attemptId,
        TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default);
}
