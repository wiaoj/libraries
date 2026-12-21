using static Wiaoj.RateLimiting.TokenBucketRateLimiter;

namespace Wiaoj.RateLimiting.Internal;

/// <summary>One retained token bucket and its expiry-list node identity.</summary>
/// <param name="Key">Partition identity this bucket belongs to.</param>
/// <param name="State">Tokens and last refill timestamp.</param>
internal readonly record struct BoundedTokenBucketEntry(string Key, BucketState State);
