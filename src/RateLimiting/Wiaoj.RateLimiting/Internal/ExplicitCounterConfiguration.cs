namespace Wiaoj.RateLimiting.Internal;

/// <summary>
/// Marker service set when counter storage was configured through the rate limiting builder.
/// Its presence tells startup validation to check the stock counter services.
/// </summary>
internal sealed class ExplicitCounterConfiguration;
