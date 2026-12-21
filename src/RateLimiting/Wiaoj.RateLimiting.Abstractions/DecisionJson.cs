namespace Wiaoj.RateLimiting;

/// <summary>Flat wire shape shared by the decision converter and its source-generated context.</summary>
internal readonly record struct DecisionJson(bool IsAllowed, TimeSpan? RetryAfter, long? Remaining,
    RateLimitRejectionReason RejectionReason);
