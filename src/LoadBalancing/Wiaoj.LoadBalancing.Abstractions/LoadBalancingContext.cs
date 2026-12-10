using System.Collections.Immutable;

namespace Wiaoj.LoadBalancing;

public readonly struct LoadBalancingContext {
    public string? SessionKey { get; init; }
    public object? State { get; init; }

    /// <summary>Endpoint IDs to exclude from this operation's eligible candidates.</summary>
    /// <remarks>
    /// Null or an empty set leaves ordinary selection unchanged. Exclusions apply only to this
    /// operation and do not change pool membership or health; separate calls may see new membership.
    /// The context holds an immutable snapshot. Add returns a new set; reassigning the caller's
    /// variable does not change an existing context. Create a new context for the next attempt's set.
    /// </remarks>
    public ImmutableHashSet<EndpointId>? Excluded { get; init; }
}

/// <summary>Determines whether a configured backend is eligible for an operation.</summary>
/// <remarks>Filters should not reenter or modify the load balancer while evaluating a backend.</remarks>
public delegate bool EndpointFilter<T>(IEndpointState<T> candidate, in LoadBalancingContext context);
