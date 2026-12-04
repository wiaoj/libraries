namespace Wiaoj.LoadBalancing;

public interface ILoadBalancingPolicy<T> {
    string Name { get; }

    /// <summary>Selects an instance from the eligible candidates, or returns null to decline.</summary>
    /// <remarks>Implementations should not reenter or modify the load balancer during selection.</remarks>
    IEndpointState<T>? Select(
        ReadOnlySpan<IEndpointState<T>> eligibleCandidates,
        in LoadBalancingContext context);
}
