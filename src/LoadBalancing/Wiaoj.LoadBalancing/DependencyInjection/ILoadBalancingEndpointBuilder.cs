namespace Wiaoj.LoadBalancing;

/// <summary>Configures an initial endpoint within its owning pool registration.</summary>
public interface ILoadBalancingEndpointBuilder<TEndpoint> {
    /// <summary>The exact owning DI service key, or null for an unkeyed pool.</summary>
    object? ServiceKey { get; }

    /// <summary>The endpoint identity within its pool.</summary>
    EndpointId Id { get; }

    /// <summary>The initial endpoint value.</summary>
    TEndpoint Endpoint { get; }

    /// <summary>Sets the endpoint's positive selection weight.</summary>
    ILoadBalancingEndpointBuilder<TEndpoint> WithWeight(int weight);

    /// <summary>Sets whether the endpoint is initially enabled.</summary>
    ILoadBalancingEndpointBuilder<TEndpoint> WithEnabled(bool enabled);

    /// <summary>Sets this endpoint's process-local concurrent-lease limit, overriding the pool default.</summary>
    ILoadBalancingEndpointBuilder<TEndpoint> WithMaxInFlight(int maxInFlight);
}
