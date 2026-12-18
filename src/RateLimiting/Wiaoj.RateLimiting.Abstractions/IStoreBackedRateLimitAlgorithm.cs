namespace Wiaoj.RateLimiting;

/// <summary>A quota algorithm that can isolate failures of its backing store.</summary>
public interface IStoreBackedRateLimitAlgorithm : IRateLimitAlgorithm {
    /// <summary>Consult the handler only for failed store operations before a decision is known.
    /// Always propagate cancellation and out-of-memory exceptions without calling the handler.
    /// Rethrow the original exception if the handler is absent or returns null. Never include
    /// diagnostics, application callbacks, or rollback of a confirmed denial in the guarded region.</summary>
    ValueTask<RateLimitDecision> TryAcquireWithStoreFallbackAsync(string key, int cost,
        Func<Exception, RateLimitDecision?>? onStoreFailure, CancellationToken cancellationToken = default);
}
