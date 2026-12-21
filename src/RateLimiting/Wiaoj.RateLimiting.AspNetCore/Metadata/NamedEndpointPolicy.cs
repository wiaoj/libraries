namespace Wiaoj.RateLimiting.AspNetCore;

/// <summary>
/// Marker metadata that binds an endpoint to a named rate limiting policy.
/// </summary>
/// <param name="Name">The registered policy name.</param>
internal sealed record NamedEndpointPolicy(string Name);
