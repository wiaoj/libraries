using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.LoadBalancing.DependencyInjection;

/// <summary>
/// Internal bridge for adapter packages that extend a pool or endpoint registration.
/// It exposes the owning collection and the exact parent identity without making
/// registration internals public.
/// </summary>
internal interface ILoadBalancingRegistrationSite {
    IServiceCollection Services { get; }
    object? ServiceKey { get; }
    EndpointId? EndpointId { get; }

    /// <summary>Rejects a late adapter call after the registration has been frozen.</summary>
    void ThrowIfFrozen();
}
