namespace Wiaoj.RateLimiting;

/// <summary>Flat wire shape for an admission.</summary>
internal readonly record struct AdmissionJson(long? Remaining);
