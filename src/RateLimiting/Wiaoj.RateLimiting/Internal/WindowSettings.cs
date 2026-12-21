namespace Wiaoj.RateLimiting.Internal;

/// <summary>A fixed or sliding time-window quota for one admission rule.</summary>
/// <param name="Limit">Maximum cost within the window.</param>
/// <param name="Window">Window duration.</param>
/// <param name="Sliding">Whether the window is weighted and sliding instead of fixed.</param>
internal sealed record WindowSettings(int Limit, TimeSpan Window, bool Sliding);
