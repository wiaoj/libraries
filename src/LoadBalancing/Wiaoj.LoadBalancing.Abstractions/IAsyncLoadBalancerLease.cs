namespace Wiaoj.LoadBalancing;

/// <summary>A selected endpoint and the capacity held until its operation settles.</summary>
public interface IAsyncLoadBalancerLease<out TEndpoint> : IAsyncDisposable {
    EndpointId EndpointId { get; }
    TEndpoint Endpoint { get; }
}
