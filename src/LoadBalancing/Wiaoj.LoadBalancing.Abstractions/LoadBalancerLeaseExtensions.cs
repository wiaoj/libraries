using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Optional outcome reporting for leases supplied by any load balancer.</summary>
public static class LoadBalancerLeaseExtensions {
    /// <summary>Records a backend outcome when the lease supports observations.</summary>
    /// <remarks>Returns false when unsupported, disabled, already observed, or released.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="lease"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="observation"/> is neither
    /// <see cref="EndpointObservation.Responded"/> nor <see cref="EndpointObservation.BackendFailure"/>.</exception>
    public static bool TryRecordObservation<T>(this ILoadBalancerLease<T> lease, EndpointObservation observation) {
        Preca.ThrowIfNull(lease, static () => new ArgumentNullException(nameof(lease)));
        Preca.ThrowIf(observation is not (EndpointObservation.Responded or EndpointObservation.BackendFailure),
            static () => new ArgumentOutOfRangeException(nameof(observation)));
        return lease is IEndpointObservation observer && observer.TryRecord(observation);
    }
}
