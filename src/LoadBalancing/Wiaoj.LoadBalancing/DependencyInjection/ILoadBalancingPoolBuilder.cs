namespace Wiaoj.LoadBalancing;

/// <summary>Configures the pool and selector for one endpoint type and DI key.</summary>
public interface ILoadBalancingPoolBuilder<TEndpoint> {
    /// <summary>The exact registration key, or null for the unkeyed registration.</summary>
    object? ServiceKey { get; }

    /// <summary>Adds an initial endpoint and returns its registration-local builder.</summary>
    ILoadBalancingEndpointBuilder<TEndpoint> AddEndpoint(EndpointId id, TEndpoint endpoint);

    /// <summary>Adds an initial endpoint with registration-local settings and returns the pool builder.</summary>
    ILoadBalancingPoolBuilder<TEndpoint> AddEndpoint(
        EndpointId id, TEndpoint endpoint, Action<ILoadBalancingEndpointBuilder<TEndpoint>> configure);

    /// <summary>Sets the options for this pool; the last call wins.</summary>
    ILoadBalancingPoolBuilder<TEndpoint> ConfigurePool(EndpointPoolOptions options);

    /// <summary>Sets the options for this selector; the last call wins.</summary>
    ILoadBalancingPoolBuilder<TEndpoint> ConfigureSelector(LoadBalancerOptions<TEndpoint> options);

    /// <summary>Sets the policy factory for this selector; the last call wins.</summary>
    ILoadBalancingPoolBuilder<TEndpoint> UsePolicy(Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy);
}
