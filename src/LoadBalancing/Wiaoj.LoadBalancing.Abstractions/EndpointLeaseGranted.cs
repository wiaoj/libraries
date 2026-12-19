using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Transfers ownership of the non-null lease to the receiver.</summary>
public sealed class EndpointLeaseGranted<TEndpoint> {
    /// <summary>Creates a grant carrying the lease its receiver must release.</summary>
    public EndpointLeaseGranted(IAsyncLoadBalancerLease<TEndpoint> lease) {
        Preca.ThrowIfNull(lease);
        Lease = lease;
    }

    /// <summary>The selected endpoint and owned capacity.</summary>
    public IAsyncLoadBalancerLease<TEndpoint> Lease { get; }
}
