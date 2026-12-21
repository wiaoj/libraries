namespace Wiaoj.RateLimiting;

/// <summary>Flat wire shape for a rejection.</summary>
internal readonly record struct RejectionJson(RateLimitRejectionReason Reason, TimeSpan? RetryAfter, long? Remaining);
