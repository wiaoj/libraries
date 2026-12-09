namespace Wiaoj.LoadBalancing;

/// <summary>Optional outcome reporting for leases supplied by any load balancer.</summary>
public static class LoadBalancerLeaseExtensions {
    /// <summary>Records a backend outcome when the lease supports observations.</summary>
    /// <remarks>Returns false when unsupported, disabled, already observed, or released.</remarks>
    public static bool TryRecordObservation<T>(this ILoadBalancerLease<T> lease, EndpointObservation observation) {
        ArgumentNullException.ThrowIfNull(lease);
        return lease is IEndpointObservation observer && observer.TryRecord(observation);
    }
}
