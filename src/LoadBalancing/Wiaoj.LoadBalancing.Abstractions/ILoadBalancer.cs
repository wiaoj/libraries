using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.LoadBalancing;

/// <summary>Selects and reserves a backend for an operation.</summary>
public interface ILoadBalancer<T> {
    string PolicyName { get; }

    /// <summary>Reserves one eligible backend. Dispose the returned lease after the operation.</summary>
    bool TryAcquire(
        in LoadBalancingContext context,
        [NotNullWhen(true)] out ILoadBalancerLease<T>? lease);
}
