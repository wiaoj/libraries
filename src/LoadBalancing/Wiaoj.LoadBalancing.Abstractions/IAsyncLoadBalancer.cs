namespace Wiaoj.LoadBalancing;

/// <summary>Optional asynchronous selection and capacity admission; separate from the synchronous selector.</summary>
public interface IAsyncLoadBalancer<TEndpoint> {
    /// <summary>Admits one operation and returns its owned endpoint lease, or a typed non-grant.</summary>
    /// <remarks>
    /// Cancellation propagates separately. A caller owns and must release a returned lease even if the token
    /// has been canceled. Request quota and circuit decisions do not belong to this contract.
    /// </remarks>
    ValueTask<EndpointLeaseResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default);
}
