namespace Wiaoj.RateLimiting;

/// <summary>Evaluates time quotas, local concurrency limits, or both for a typed request.</summary>
public interface IRequestLimiter<in TRequest> where TRequest : notnull {
    /// <summary>Reserves one slot per matching concurrency rule, then spends cost at each matching time rule.
    /// Always dispose the permit when work stops. Time-only policies return a reusable no-op permit. Earlier debits survive later refusals or failures.</summary>
    ValueTask<ConcurrencyAcquisition> TryAcquireAsync(TRequest request, int cost = 1, CancellationToken cancellationToken = default);

    /// <summary>Reclaims fully replenished inline token buckets without evaluating a request.</summary>
    int PruneIdle();
}

/// <summary>How a request scope handles classified provider failures. Caller cancellation always propagates.</summary>
public enum StoreFailureBehavior {
    /// <summary>Rethrow the exception. This is the default.</summary>
    Propagate,
    /// <summary>Reject with StoreUnavailable and no fabricated retry estimate.</summary>
    FailClosed,
    /// <summary>Continue to the next rule without confirmation of this debit.</summary>
    FailOpen
}
