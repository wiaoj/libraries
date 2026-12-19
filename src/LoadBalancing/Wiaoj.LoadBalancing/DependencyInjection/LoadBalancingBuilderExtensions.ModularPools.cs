using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public static partial class LoadBalancingBuilderExtensions {
    /// <summary>Registers an unkeyed pool and selector through a registration-local builder.</summary>
    /// <remarks>The callback runs only for a new registration; the first complete registration wins.</remarks>
    public static ILoadBalancingBuilder AddPool<TEndpoint>(
        this ILoadBalancingBuilder builder, Action<ILoadBalancingPoolBuilder<TEndpoint>> configure) =>
        RegisterModularPool(builder, null, configure);

    /// <summary>Registers a pool and selector under a specific DI key through a local builder.</summary>
    /// <remarks>The supplied key is carried into all endpoint callbacks for this pool.</remarks>
    public static ILoadBalancingBuilder AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder, object serviceKey, Action<ILoadBalancingPoolBuilder<TEndpoint>> configure) {
        ValidateServiceKey(serviceKey);
        return RegisterModularPool(builder, serviceKey, configure);
    }

    /// <summary>Adds an initial endpoint using a validated string identity.</summary>
    public static ILoadBalancingPoolBuilder<TEndpoint> AddEndpoint<TEndpoint>(
        this ILoadBalancingPoolBuilder<TEndpoint> pool, string id, TEndpoint endpoint,
        Action<ILoadBalancingEndpointBuilder<TEndpoint>>? configure = null) {
        Preca.ThrowIfNull(pool);
        return pool.AddEndpoint(EndpointId.From(id), endpoint, configure);
    }

    /// <summary>Selects round robin for this pool's selector.</summary>
    public static ILoadBalancingPoolBuilder<TEndpoint> UseRoundRobin<TEndpoint>(this ILoadBalancingPoolBuilder<TEndpoint> pool) {
        Preca.ThrowIfNull(pool);
        return pool.UsePolicy(static _ => new RoundRobinPolicy<TEndpoint>());
    }

    private static ILoadBalancingBuilder RegisterModularPool<TEndpoint>(
        ILoadBalancingBuilder builder, object? serviceKey, Action<ILoadBalancingPoolBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(configure);
        var policy = new ModularPolicyFactory<TEndpoint>();
        EndpointPoolOptions poolOptions = EndpointPoolOptions.Default;
        LoadBalancerOptions<TEndpoint> selectorOptions = LoadBalancerOptions<TEndpoint>.Default;
        return RegisterPool<TEndpoint>(builder, serviceKey, () => {
            var plan = new LoadBalancingPoolBuilder<TEndpoint>(serviceKey);
            configure(plan);
            policy.Create = plan.CreatePolicy;
            poolOptions = plan.PoolOptions;
            selectorOptions = plan.SelectorOptions;
            EndpointDefinition<TEndpoint>[] definitions = plan.Snapshot();
            return _ => definitions;
        }, policy.Resolve, options => {
            options.Pool = poolOptions;
            options.Selector = selectorOptions;
        });
    }

    // The descriptor holds the selected factory, not the registration callbacks or temporary builders.
    private sealed class ModularPolicyFactory<TEndpoint> {
        internal Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> Create { get; set; } =
            static _ => new RoundRobinPolicy<TEndpoint>();
        internal ILoadBalancingPolicy<TEndpoint> Resolve(IServiceProvider provider) => Create(provider);
    }
}
