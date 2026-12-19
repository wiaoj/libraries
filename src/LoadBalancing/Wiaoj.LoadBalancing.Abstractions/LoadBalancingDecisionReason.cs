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
