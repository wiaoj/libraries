namespace Wiaoj.LoadBalancing;

public enum LoadBalancingDecisionReason {
    Selected,
    NoBackends,
    NoEligibleBackends,
    PolicyDeclined,
    InvalidPolicySelection,
    PreviewUnsupported,
    /// <summary>The selected backend became unavailable while policy selection was in progress.</summary>
    SelectionBecameUnavailable,
    /// <summary>An endpoint was eligible, but aggregate local pool capacity is full.</summary>
    PoolSaturated,
    /// <summary>This pool does not permit synchronous acquisition because external capacity is required.</summary>
    ExternalCapacityRequired
}

/// <summary>A bounded decision summary. Does not contain request context or backend addresses.</summary>
public readonly record struct LoadBalancingDecision(
    LoadBalancingDecisionReason Reason,
    EndpointId SelectedEndpointId,
    int Eligible,
    int Disabled,
    int Draining,
    int Saturated,
    int Cooling,
    int Filtered) {
    /// <summary>Backends excluded because the opt-in readiness check has not succeeded.</summary>
    public int Unready { get; init; }

    /// <summary>Current pool registrations excluded by <see cref="LoadBalancingContext.Excluded"/>.</summary>
    /// <remarks>Counted before other eligibility checks. Unknown IDs and internal quota exclusions are not included.</remarks>
    public int Excluded { get; init; }
}
