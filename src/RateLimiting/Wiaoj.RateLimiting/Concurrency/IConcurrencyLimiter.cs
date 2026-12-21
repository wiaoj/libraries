#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Fail-fast admission for a typed workload.</summary>
public interface IConcurrencyLimiter<in TRequest> where TRequest : notnull {
    /// <summary>Returns immediately. Cancellation before admission throws. After admission only disposal releases the slot.</summary>
    ConcurrencyAcquisition TryAcquire(TRequest request, CancellationToken cancellationToken = default);
}
