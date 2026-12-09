using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.LoadBalancing;

/// <summary>Selects and reserves a backend for an operation.</summary>
public interface ILoadBalancer<T> {
    string PolicyName { get; }

    /// <summary>Reserves one eligible backend. Dispose the returned lease after the operation.</summary>
    bool TryAcquire(
        in LoadBalancingContext context,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease);

    /// <summary>Reserves one eligible backend other than the supplied endpoint IDs.</summary>
    /// <remarks>
    /// Exclusions apply only to this call and do not change pool membership or health.
    /// Do not modify the set during the call. Separate calls can observe different pool membership.
    /// </remarks>
    bool TryAcquireExcluding(
        in LoadBalancingContext context,
        IReadOnlySet<EndpointId> excluded,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease);
}
