namespace Wiaoj.RateLimiting.Internal;

/// <summary>Local concurrency limits for one rule.</summary>
/// <param name="Permits">Maximum concurrent permits per active key.</param>
/// <param name="MaxActiveKeys">Maximum number of active keys retained.</param>
internal sealed record ConcurrencySettings(int Permits, int MaxActiveKeys);
