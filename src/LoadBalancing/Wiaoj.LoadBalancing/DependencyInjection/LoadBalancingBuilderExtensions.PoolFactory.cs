using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

public static partial class LoadBalancingBuilderExtensions {
    /// <summary>Registers a pool whose initial endpoints are resolved from the root provider.</summary>
    /// <remarks>The factory runs at pool singleton activation. Repeated complete registrations retain the first factory.</remarks>
    public static ILoadBalancingBuilder AddPool<TEndpoint>(
        this ILoadBalancingBuilder builder,
        Func<IServiceProvider, IEnumerable<EndpointDefinition<TEndpoint>>> createDefinitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy) =>
        RegisterPoolFactory(builder, null, createDefinitions, createPolicy, configure: null);

    /// <summary>Registers a provider-backed pool with explicit registration-time settings.</summary>
    public static ILoadBalancingBuilder AddPool<TEndpoint>(
        this ILoadBalancingBuilder builder,
        Func<IServiceProvider, IEnumerable<EndpointDefinition<TEndpoint>>> createDefinitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>> configure) {
        Preca.ThrowIfNull(configure);
        return RegisterPoolFactory(builder, null, createDefinitions, createPolicy, configure);
    }

    /// <summary>Registers a pool under the exact DI key with provider-backed initial endpoints.</summary>
    /// <remarks>The factory runs at pool singleton activation and receives the root provider.</remarks>
    public static ILoadBalancingBuilder AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder, object serviceKey,
        Func<IServiceProvider, IEnumerable<EndpointDefinition<TEndpoint>>> createDefinitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy) {
        ValidateServiceKey(serviceKey);
        return RegisterPoolFactory(builder, serviceKey, createDefinitions, createPolicy, configure: null);
    }

    /// <summary>Registers a keyed provider-backed pool with explicit registration-time settings.</summary>
    public static ILoadBalancingBuilder AddKeyedPool<TEndpoint>(
        this ILoadBalancingBuilder builder, object serviceKey,
        Func<IServiceProvider, IEnumerable<EndpointDefinition<TEndpoint>>> createDefinitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>> configure) {
        ValidateServiceKey(serviceKey);
        Preca.ThrowIfNull(configure);
        return RegisterPoolFactory(builder, serviceKey, createDefinitions, createPolicy, configure);
    }

    private static ILoadBalancingBuilder RegisterPoolFactory<TEndpoint>(
        ILoadBalancingBuilder builder, object? serviceKey,
        Func<IServiceProvider, IEnumerable<EndpointDefinition<TEndpoint>>> createDefinitions,
        Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy,
        Action<LoadBalancingRegistrationOptions<TEndpoint>>? configure) =>
        RegisterPool(builder, serviceKey, () => {
            Preca.ThrowIfNull(createDefinitions);
            Preca.ThrowIfNull(createPolicy);
            return provider => [.. createDefinitions(provider) ??
                throw new InvalidOperationException("The endpoint definitions factory returned null.")];
        }, createPolicy, configure);
}
