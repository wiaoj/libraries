#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>One owned reservation. Dispose after work stops. Repeated disposal is harmless.</summary>
public interface IConcurrencyPermit : IDisposable;
