namespace Wiaoj.RateLimiting;

/// <summary>Fail-fast admission for a typed workload.</summary>
public interface IConcurrencyLimiter<in TRequest> where TRequest : notnull {
    /// <summary>Returns immediately. Cancellation before admission throws. After admission only disposal releases the slot.</summary>
    ConcurrencyAcquisition TryAcquire(TRequest request, CancellationToken cancellationToken = default);
}
