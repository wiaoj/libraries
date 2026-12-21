namespace Wiaoj.RateLimiting.Internal;

/// <summary>How one admission rule classifies store failures and which fallback it uses.</summary>
/// <param name="Behavior">Whether failures propagate, fail open or fail closed.</param>
/// <param name="IsStoreFailure">Predicate that recognizes a failure of the backing store.</param>
internal sealed record FailureSettings(StoreFailureBehavior Behavior, Predicate<Exception> IsStoreFailure);
