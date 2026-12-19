namespace Wiaoj.LoadBalancing;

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
