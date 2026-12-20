namespace Wiaoj.LoadBalancing.Resilience.Internal;

// The Resilience executor is built on the asynchronous admission seam. A synchronous selector
// already owns lease accounting, so this adapter only changes the return shape and forwards
// observations to the real lease exactly once.
internal sealed class SynchronousAsyncLoadBalancer<TEndpoint>(ILoadBalancer<TEndpoint> selector)
    : IAsyncLoadBalancer<TEndpoint> {
    public ValueTask<EndpointLeaseResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if(!selector.TryAcquire(context, out ILoadBalancerLease<TEndpoint>? lease))
            return ValueTask.FromResult<EndpointLeaseResult<TEndpoint>>(EndpointLeaseResult<TEndpoint>.NoEligibleEndpoint);

        return ValueTask.FromResult<EndpointLeaseResult<TEndpoint>>(
            new EndpointLeaseGranted<TEndpoint>(new AsyncLease(lease)));
    }

    private sealed class AsyncLease(ILoadBalancerLease<TEndpoint> lease)
        : IAsyncLoadBalancerLease<TEndpoint>, IEndpointObservation {
        public EndpointId EndpointId => lease.EndpointId;
        public TEndpoint Endpoint => lease.Endpoint;

        public ValueTask DisposeAsync() {
            lease.Dispose();
            return ValueTask.CompletedTask;
        }

        public bool TryRecord(EndpointObservation outcome) => lease.TryRecordObservation(outcome);
    }
}
