using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.LoadBalancing.DependencyInjection;
using Wiaoj.LoadBalancing.Resilience;
using Wiaoj.LoadBalancing.Resilience.DependencyInjection;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.LoadBalancing;
#pragma warning restore IDE0130

/// <summary>Opt-in Resilience policy binding for pool and endpoint registrations.</summary>
/// <remarks>
/// Binding is registration-local and idempotent per DI key. An endpoint binding overrides its pool
/// binding for that endpoint only. The bound policies are resolved when the resilient executor is
/// activated, not while the service collection is being configured.
/// </remarks>
public static class LoadBalancingResilienceBuilderExtensions {
    /// <summary>Configures Resilience policy references for every endpoint in this pool.</summary>
    public static ILoadBalancingPoolBuilder<TEndpoint> UseResilience<TEndpoint>(
        this ILoadBalancingPoolBuilder<TEndpoint> pool,
        Action<ILoadBalancingResilienceBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(pool);
        Preca.ThrowIfNull(configure);
        if(pool is not LoadBalancingPoolBuilder<TEndpoint> registration)
            throw new InvalidOperationException("Resilience binding requires a pool registration created by AddLoadBalancing.");

        configure(Create<TEndpoint>(registration.Services, pool.ServiceKey, endpointId: null));
        EnsureExecutor<TEndpoint>(registration.Services, pool.ServiceKey);
        return pool;
    }

    /// <summary>Configures Resilience policy references for one endpoint, overriding its pool binding.</summary>
    public static ILoadBalancingEndpointBuilder<TEndpoint> UseResilience<TEndpoint>(
        this ILoadBalancingEndpointBuilder<TEndpoint> endpoint,
        Action<ILoadBalancingResilienceBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(endpoint);
        Preca.ThrowIfNull(configure);
        if(endpoint is not LoadBalancingPoolBuilder<TEndpoint>.EndpointBuilder registration)
            throw new InvalidOperationException("Resilience binding requires an endpoint registration created by AddLoadBalancing.");

        configure(Create<TEndpoint>(registration.Owner.Services, endpoint.ServiceKey, endpoint.Id));
        EnsureExecutor<TEndpoint>(registration.Owner.Services, endpoint.ServiceKey);
        return endpoint;
    }

    private static LoadBalancingResilienceBuilder<TEndpoint> Create<TEndpoint>(
        IServiceCollection services, object? serviceKey, EndpointId? endpointId) {
        LoadBalancingResilienceRegistry<TEndpoint> registry = GetOrAddRegistry<TEndpoint>(services);
        return new(registry.Get(serviceKey), serviceKey, endpointId);
    }

    private static LoadBalancingResilienceRegistry<TEndpoint> GetOrAddRegistry<TEndpoint>(IServiceCollection services) {
        ServiceDescriptor? existing = services.FirstOrDefault(
            descriptor => descriptor.ServiceType == typeof(LoadBalancingResilienceRegistry<TEndpoint>));
        if(existing is not null) {
            return existing.ImplementationInstance as LoadBalancingResilienceRegistry<TEndpoint>
                ?? throw new InvalidOperationException(
                    $"A competing registration for '{typeof(LoadBalancingResilienceRegistry<TEndpoint>)}' exists.");
        }

        var registry = new LoadBalancingResilienceRegistry<TEndpoint>();
        services.AddSingleton(registry);
        return registry;
    }

    private static void EnsureExecutor<TEndpoint>(IServiceCollection services, object? serviceKey) {
        if(serviceKey is null) {
            services.TryAddSingleton<ILoadBalancingResilientExecutor<TEndpoint>>(provider =>
                new LoadBalancingResilienceExecutor<TEndpoint>(
                    provider.GetRequiredService<ILoadBalancer<TEndpoint>>(),
                    provider.GetRequiredService<LoadBalancingResilienceRegistry<TEndpoint>>(),
                    serviceKey: null,
                    provider,
                    provider.GetService<TimeProvider>()));
            return;
        }

        services.TryAddKeyedSingleton<ILoadBalancingResilientExecutor<TEndpoint>>(serviceKey, (provider, _) =>
            new LoadBalancingResilienceExecutor<TEndpoint>(
                provider.GetRequiredKeyedService<ILoadBalancer<TEndpoint>>(serviceKey),
                provider.GetRequiredService<LoadBalancingResilienceRegistry<TEndpoint>>(),
                serviceKey,
                provider,
                provider.GetService<TimeProvider>()));
    }
}
