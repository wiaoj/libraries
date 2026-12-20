using Wiaoj.LoadBalancing.DependencyInjection;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Preconditions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wiaoj.LoadBalancing;

public static partial class LoadBalancingBuilderExtensions {
    /// <summary>Registers an unkeyed pool and returns its registration-local builder.</summary>
    /// <remarks>
    /// Configure before resolving the pool: the first pool or selector activation freezes the definition.
    /// Repeating an already complete registration returns a detached builder and cannot modify the first.
    /// </remarks>
    public static ILoadBalancingPoolBuilder<TEndpoint> AddPool<TEndpoint>(this ILoadBalancingBuilder builder) =>
        RegisterFluentPool<TEndpoint>(builder, null);

    /// <summary>Registers an unkeyed pool and selector through a registration-local builder.</summary>
    /// <remarks>The callback runs only for a new registration; the first complete registration wins.</remarks>
    public static ILoadBalancingBuilder AddPool<TEndpoint>(
        this ILoadBalancingBuilder builder, Action<ILoadBalancingPoolBuilder<TEndpoint>> configure) =>
        RegisterModularPool(builder, null, configure);

    /// <summary>Registers an exact keyed pool and returns its registration-local builder.</summary>
    /// <remarks>
    /// Configure before resolving the pool: the first pool or selector activation freezes the definition.
    /// Repeating an already complete registration returns a detached builder and cannot modify the first.
    /// </remarks>
    public static ILoadBalancingPoolBuilder<TEndpoint> AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder, object serviceKey) {
        ValidateServiceKey(serviceKey);
        return RegisterFluentPool<TEndpoint>(builder, serviceKey);
    }

    /// <summary>Registers a pool and selector under a specific DI key through a local builder.</summary>
    /// <remarks>The supplied key is carried into all endpoint callbacks for this pool.</remarks>
    public static ILoadBalancingBuilder AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder, object serviceKey, Action<ILoadBalancingPoolBuilder<TEndpoint>> configure) {
        ValidateServiceKey(serviceKey);
        return RegisterModularPool(builder, serviceKey, configure);
    }

    /// <summary>Adds an initial endpoint using a validated string identity and returns its builder.</summary>
    public static ILoadBalancingEndpointBuilder<TEndpoint> AddEndpoint<TEndpoint>(
        this ILoadBalancingPoolBuilder<TEndpoint> pool, string id, TEndpoint endpoint) {
        Preca.ThrowIfNull(pool);
        return pool.AddEndpoint(EndpointId.From(id), endpoint);
    }

    /// <summary>Configures an initial endpoint using a validated string identity and returns the pool builder.</summary>
    public static ILoadBalancingPoolBuilder<TEndpoint> AddEndpoint<TEndpoint>(
        this ILoadBalancingPoolBuilder<TEndpoint> pool, string id, TEndpoint endpoint,
        Action<ILoadBalancingEndpointBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(pool);
        return pool.AddEndpoint(EndpointId.From(id), endpoint, configure);
    }

    /// <summary>Selects round robin for this pool's selector.</summary>
    public static ILoadBalancingPoolBuilder<TEndpoint> UseRoundRobin<TEndpoint>(this ILoadBalancingPoolBuilder<TEndpoint> pool) {
        Preca.ThrowIfNull(pool);
        return pool.UsePolicy(static _ => new RoundRobinPolicy<TEndpoint>());
    }

    /// <summary>Selects the policy registered as a keyed service under <paramref name="policyKey"/>.</summary>
    /// <remarks>The key is resolved from the provider when the selector activates, not during registration.</remarks>
    public static ILoadBalancingPoolBuilder<TEndpoint> UsePolicy<TEndpoint>(
        this ILoadBalancingPoolBuilder<TEndpoint> pool, object policyKey) {
        Preca.ThrowIfNull(pool);
        Preca.ThrowIfNull(policyKey);
        return pool.UsePolicy(provider =>
            provider.GetRequiredKeyedService<ILoadBalancingPolicy<TEndpoint>>(policyKey));
    }

    /// <summary>Selects the policy registered by its concrete service type.</summary>
    /// <remarks>The type is resolved from the provider when the selector activates, not during registration.</remarks>
    public static ILoadBalancingPoolBuilder<TEndpoint> UsePolicy<TEndpoint, TPolicy>(
        this ILoadBalancingPoolBuilder<TEndpoint> pool)
        where TPolicy : class, ILoadBalancingPolicy<TEndpoint> {
        Preca.ThrowIfNull(pool);
        return pool.UsePolicy(static provider => provider.GetRequiredService<TPolicy>());
    }

    private static ILoadBalancingBuilder RegisterModularPool<TEndpoint>(
        ILoadBalancingBuilder builder, object? serviceKey, Action<ILoadBalancingPoolBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);
        var services = builder.Services;
        if(IsPoolRegistered<TEndpoint>(services, serviceKey))
            return builder;

        int before = services.Count;
        try {
            var plan = new LoadBalancingPoolBuilder<TEndpoint>(services, serviceKey);
            configure(plan);
            // Keep callback validation atomic: publish only if it succeeds and has not registered
            // the same pool through another registration path while it was running.
            var snapshot = plan.Freeze();
            if(!IsPoolRegistered<TEndpoint>(services, serviceKey))
                PublishModularPool<TEndpoint>(services, serviceKey, () => snapshot);
            return builder;
        } catch {
            // Adapter callbacks may add descriptors while the pool is still being configured.
            // A failed callback must leave the collection exactly as it found it.
            while(services.Count > before)
                services.RemoveAt(services.Count - 1);
            throw;
        }
    }

    private static ILoadBalancingPoolBuilder<TEndpoint> RegisterFluentPool<TEndpoint>(
        ILoadBalancingBuilder builder, object? serviceKey) {
        Preca.ThrowIfNull(builder);
        var services = builder.Services;
        var plan = new LoadBalancingPoolBuilder<TEndpoint>(services, serviceKey);
        if(!IsPoolRegistered<TEndpoint>(services, serviceKey))
            PublishModularPool<TEndpoint>(services, serviceKey, plan.Freeze);
        return plan;
    }

    private static void PublishModularPool<TEndpoint>(IServiceCollection services, object? serviceKey,
        Func<LoadBalancingPoolBuilder<TEndpoint>.Snapshot> freeze) =>
        PublishPool<TEndpoint>(services, serviceKey, provider => {
            var snapshot = freeze();
            return new(snapshot.Endpoints, snapshot.PoolOptions,
                LoadBalancingInstrumentation.Logger(provider.GetService<ILoggerFactory>()));
        }, (provider, pool) => {
            var snapshot = freeze();
            return new LoadBalancer<TEndpoint>(pool, snapshot.CreatePolicy(provider), snapshot.SelectorOptions);
        });
}
