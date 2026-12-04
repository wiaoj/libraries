namespace Wiaoj.RateLimiting.AspNetCore;

/// <summary>A named rate limit policy and its request-specific counter key.</summary>
/// <param name="PolicyName">The registered policy name.</param>
/// <param name="Key">The counter key within that policy.</param>
public readonly record struct RateLimitTier(string PolicyName, string Key);
