namespace Wiaoj.RateLimiting.Internal;

/// <summary>The compiled settings for one rule in a typed admission policy tree.</summary>
/// <param name="Limit">Local concurrency settings, when the rule reserves permits.</param>
/// <param name="Policy">A named policy to reuse, when the rule references one.</param>
/// <param name="Bucket">In-memory token bucket settings, when the rule owns a bucket.</param>
/// <param name="Window">Counter-backed window settings, when the rule owns a window.</param>
/// <param name="Failure">Store failure handling, when the rule has a store boundary.</param>
internal sealed record AdmissionSettings(
    ConcurrencySettings? Limit,
    string? Policy,
    BucketSettings? Bucket,
    WindowSettings? Window,
    FailureSettings? Failure);
