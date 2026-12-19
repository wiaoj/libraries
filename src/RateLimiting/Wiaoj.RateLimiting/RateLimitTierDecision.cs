namespace Wiaoj.RateLimiting;

/// <summary>The result of checking ordered rate limit tiers.</summary>
/// <param name="Decision">The first denial, or the last tier's allowed decision.</param>
/// <param name="RejectedPolicyName">The first policy to deny the acquisition, or null when allowed.</param>
public readonly record struct RateLimitTierDecision(RateLimitDecision Decision, string? RejectedPolicyName);
