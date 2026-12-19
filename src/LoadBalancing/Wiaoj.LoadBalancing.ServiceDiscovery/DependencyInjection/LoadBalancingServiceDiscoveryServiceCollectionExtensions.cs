using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.ServiceDiscovery;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>Registers the optional Service Discovery to LoadBalancing bridge.</summary>
public static class LoadBalancingServiceDiscoveryServiceCollectionExtensions {
    /// <summary>Adds one singleton bridge over an already registered endpoint pool.</summary>
    /// <remarks>
    /// The pool must be registered in this collection, keyed with the configured key when one is set.
    /// The bridge does not start a discovery subscription; call its RunAsync with the source and an
    /// incarnation that increases on every reconnect.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configures the endpoint mapping and optional pool key.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddLoadBalancingServiceDiscoveryBridge<TEndpoint>(
        this IServiceCollection services, Action<LoadBalancingServiceDiscoveryOptions<TEndpoint>>? configure = null) {
        Preca.ThrowIfNull(services);

        LoadBalancingServiceDiscoveryOptions<TEndpoint> options = new();
        configure?.Invoke(options);
        if(options.Map is null)
            throw new InvalidOperationException("A ServiceEndpoint mapping is required.");

        services.AddSingleton(provider => {
            IEndpointPool<TEndpoint> pool = options.PoolKey is null
                ? provider.GetRequiredService<IEndpointPool<TEndpoint>>()
                : provider.GetRequiredKeyedService<IEndpointPool<TEndpoint>>(options.PoolKey);
            return new ServiceDiscoveryEndpointPoolBridge<TEndpoint>(pool, options.Map,
                provider.GetService<TimeProvider>());
        });
        return services;
    }
}
