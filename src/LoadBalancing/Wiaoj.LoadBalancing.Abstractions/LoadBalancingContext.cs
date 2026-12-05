namespace Wiaoj.LoadBalancing;

public readonly struct LoadBalancingContext {
    public string? SessionKey { get; init; }
    public object? State { get; init; }
}

/// <summary>Determines whether a configured backend is eligible for an operation.</summary>
/// <remarks>Filters should not reenter or modify the load balancer while evaluating a backend.</remarks>
public delegate bool EndpointFilter<T>(IEndpointState<T> candidate, in LoadBalancingContext context);
