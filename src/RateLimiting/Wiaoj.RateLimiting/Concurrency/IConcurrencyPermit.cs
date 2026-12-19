namespace Wiaoj.RateLimiting;

/// <summary>One owned reservation. Dispose after work stops. Repeated disposal is harmless.</summary>
public interface IConcurrencyPermit : IDisposable;
