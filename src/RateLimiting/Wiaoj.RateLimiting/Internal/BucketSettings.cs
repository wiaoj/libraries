namespace Wiaoj.RateLimiting.Internal;

/// <summary>In-memory token bucket settings for one admission rule.</summary>
/// <param name="Capacity">Maximum tokens.</param>
/// <param name="Window">Time to refill the full capacity.</param>
/// <param name="MaxKeys">Maximum tracked bucket identities.</param>
internal sealed record BucketSettings(int Capacity, TimeSpan Window, int MaxKeys);
