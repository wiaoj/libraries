namespace Wiaoj.RateLimiting.Internal;

/// <summary>One resolved admission rule: its index, algorithm or bucket, and store fallback.</summary>
/// <param name="Index">Rule index in the policy tree.</param>
/// <param name="Algorithm">Named or counter-backed algorithm, when the rule charges one.</param>
/// <param name="Bucket">In-memory bucket, when the rule owns one.</param>
/// <param name="Fallback">Store failure fallback, when the rule has one.</param>
internal sealed record Quota(
    int Index,
    IRateLimitAlgorithm? Algorithm,
    BoundedTokenBuckets? Bucket,
    Func<Exception, RateLimitDecision?>? Fallback);
