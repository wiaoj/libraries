namespace Wiaoj.RateLimiting;

/// <summary>How a request scope handles classified provider failures. Caller cancellation always propagates.</summary>
public enum StoreFailureBehavior {
    /// <summary>Rethrow the exception. This is the default.</summary>
    Propagate,
    /// <summary>Reject with StoreUnavailable and no fabricated retry estimate.</summary>
    FailClosed,
    /// <summary>Continue to the next rule without confirmation of this debit.</summary>
    FailOpen
}
