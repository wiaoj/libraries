namespace Wiaoj.LoadBalancing;

/// <summary>A read-only view of a backend and its active leases.</summary>
public interface IEndpointState<out T> {
    EndpointId Id { get; }
    T Endpoint { get; }
    int Weight { get; }
    /// <summary>The administrative enable flag, not overall eligibility.</summary>
    /// <remarks>A backend may also be draining, saturated, cooling down, not ready, or excluded by a selector's filter.</remarks>
    bool IsEnabled { get; }
    int InFlight { get; }
}
