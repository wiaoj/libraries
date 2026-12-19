namespace Wiaoj.RateLimiting;

/// <summary>Why admission was refused, independent of any retry estimate.</summary>
public enum RateLimitRejectionReason : byte {
    /// <summary>The request was admitted.</summary>
    Admitted = 0,
    /// <summary>The limiter supplied no specific cause.</summary>
    Unspecified = 1,
    /// <summary>The available quota cannot cover this request.</summary>
    QuotaExceeded = 2,
    /// <summary>The cost cannot fit even at full capacity.</summary>
    CostExceedsCapacity = 3,
    /// <summary>The rule cannot track another active key.</summary>
    PartitionLimitReached = 4,
    /// <summary>All concurrent permits for this key are in use.</summary>
    ConcurrencyLimitReached = 5,
    /// <summary>A fail-closed provider could not confirm admission.</summary>
    StoreUnavailable = 6,
    /// <summary>An acquisition loop stopped on caller cancellation before committing.</summary>
    AcquisitionCanceled = 7
}
