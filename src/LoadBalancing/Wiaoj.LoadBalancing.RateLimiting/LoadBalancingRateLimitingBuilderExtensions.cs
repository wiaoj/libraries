using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.DependencyInjection;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>
/// Binds RateLimiting policies to the exact pool or endpoint registration being configured.
/// </summary>
/// <remarks>
/// The parent DI key and endpoint ID are supplied to the callback; callers never repeat them.
/// A reference is registered once per slot. A different reference for an already-bound slot is
/// rejected before any service descriptor is added. Inline policy configuration through
/// <c>IRateLimitPolicyBuilder</c> is deliberately a later increment.
/// </remarks>
public static class LoadBalancingRateLimitingBuilderExtensions {
    /// <summary>Binds policies for one pool and returns the same pool builder.</summary>
    public static ILoadBalancingPoolBuilder<TEndpoint> UseRateLimiting<TEndpoint>(
        this ILoadBalancingPoolBuilder<TEndpoint> builder,
        Action<ILoadBalancingRateLimitingBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(builder);
        Apply(RegistrationSite(builder), configure);
        return builder;
    }

    /// <summary>Binds policies for one endpoint and returns the same endpoint builder.</summary>
    public static ILoadBalancingEndpointBuilder<TEndpoint> UseRateLimiting<TEndpoint>(
        this ILoadBalancingEndpointBuilder<TEndpoint> builder,
        Action<ILoadBalancingRateLimitingBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(builder);
        Apply(RegistrationSite(builder), configure);
        return builder;
    }

    private static ILoadBalancingRegistrationSite RegistrationSite<TBuilder>(TBuilder builder) =>
        builder as ILoadBalancingRegistrationSite ??
        throw new NotSupportedException("This builder is not an extensible load-balancing registration.");

    private static void Apply<TEndpoint>(ILoadBalancingRegistrationSite site,
        Action<ILoadBalancingRateLimitingBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(configure);
        site.ThrowIfFrozen();
        var services = site.Services;
        object? key = site.ServiceKey;
        var existing = FindRegistration<TEndpoint>(services, key);
        bool hasRuntime = services.Any(descriptor =>
            descriptor.ServiceType == typeof(ILoadBalancingRateLimited<TEndpoint>) && MatchesKey(descriptor, key));

        if(existing is null) {
            if(hasRuntime)
                throw new InvalidOperationException("The rate limiting registration is partial: a runtime service exists without its policy marker.");
            var staged = new LoadBalancingRateLimitingRegistration<TEndpoint>();
            configure(new LoadBalancingRateLimitingBuilder<TEndpoint>(staged, key, site.EndpointId));
            AddRegistration(services, key, staged);
            return;
        }

        if(!hasRuntime)
            throw new InvalidOperationException("The rate limiting registration is partial: its policy marker exists without a runtime service.");

        var candidate = existing.Clone();
        configure(new LoadBalancingRateLimitingBuilder<TEndpoint>(candidate, key, site.EndpointId));
        // Commit validates every staged reference before assigning any of them.
        existing.Commit(candidate);
    }

    private static LoadBalancingRateLimitingRegistration<TEndpoint>? FindRegistration<TEndpoint>(
        IServiceCollection services, object? key) {
        foreach(var descriptor in services) {
            if(descriptor.ServiceType != typeof(LoadBalancingRateLimitingRegistration<TEndpoint>) ||
                !MatchesKey(descriptor, key))
                continue;
            return key is null ? descriptor.ImplementationInstance as LoadBalancingRateLimitingRegistration<TEndpoint> :
                descriptor.KeyedImplementationInstance as LoadBalancingRateLimitingRegistration<TEndpoint>;
        }
        return null;
    }

    private static void AddRegistration<TEndpoint>(IServiceCollection services, object? key,
        LoadBalancingRateLimitingRegistration<TEndpoint> registration) {
        services.Add(key is null
            ? ServiceDescriptor.Singleton(registration)
            : ServiceDescriptor.KeyedSingleton(key, registration));

        ILoadBalancingRateLimited<TEndpoint> Create(IServiceProvider provider) {
            var selector = key is null ? provider.GetRequiredService<ILoadBalancer<TEndpoint>>() :
                provider.GetRequiredKeyedService<ILoadBalancer<TEndpoint>>(key);
            if(selector is not LoadBalancer<TEndpoint> concrete)
                throw new InvalidOperationException("Rate limiting policy binding requires the built-in LoadBalancer<T> selector.");
            var policies = key is null ? provider.GetRequiredService<LoadBalancingRateLimitingRegistration<TEndpoint>>() :
                provider.GetRequiredKeyedService<LoadBalancingRateLimitingRegistration<TEndpoint>>(key);
            return new LoadBalancingRateLimited<TEndpoint>(concrete, policies, provider);
        }

        services.Add(key is null
            ? ServiceDescriptor.Singleton<ILoadBalancingRateLimited<TEndpoint>>(Create)
            : ServiceDescriptor.KeyedSingleton<ILoadBalancingRateLimited<TEndpoint>>(key, (provider, _) => Create(provider)));
    }

    private static bool MatchesKey(ServiceDescriptor descriptor, object? key) =>
        key is null ? !descriptor.IsKeyedService :
            descriptor.IsKeyedService && !ReferenceEquals(descriptor.ServiceKey, KeyedService.AnyKey) &&
            Equals(descriptor.ServiceKey, key);
}
