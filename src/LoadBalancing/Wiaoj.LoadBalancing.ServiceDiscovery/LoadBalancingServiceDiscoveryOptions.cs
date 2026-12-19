using Wiaoj.ServiceDiscovery;

namespace Wiaoj.LoadBalancing.ServiceDiscovery;

/// <summary>Configuration for the Service Discovery bridge registration.</summary>
public sealed class LoadBalancingServiceDiscoveryOptions<TEndpoint> {
    /// <summary>Maps a discovered host and port to the pool's endpoint value. Required.</summary>
    public Func<ServiceEndpoint, TEndpoint>? Map { get; set; }

    /// <summary>The DI key of the target pool; null uses the unkeyed registration.</summary>
    public object? PoolKey { get; set; }
}
