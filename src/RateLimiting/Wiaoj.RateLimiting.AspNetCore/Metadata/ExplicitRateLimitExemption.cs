namespace Wiaoj.RateLimiting.AspNetCore;

/// <summary>
/// Marker metadata that exempts an endpoint explicitly, even when other rate limiting metadata is present.
/// </summary>
internal sealed class ExplicitRateLimitExemption;
