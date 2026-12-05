namespace Wiaoj.Resilience;

/// <summary>Determines how hedging treats a returned attempt outcome.</summary>
public enum HedgeOutcome {
    /// <summary>The result can win the race.</summary>
    Accept,

    /// <summary>The result cannot win if there is an acceptable alternative.</summary>
    Reject,

    /// <summary>A confirmed quota rejection is terminal and must not trigger a new attempt.</summary>
    QuotaRejected,
}
