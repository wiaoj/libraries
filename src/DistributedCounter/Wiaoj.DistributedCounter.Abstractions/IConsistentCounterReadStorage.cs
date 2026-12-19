namespace Wiaoj.DistributedCounter;

/// <summary>Optional consistent read of explicitly resolved physical keys in one storage instance.</summary>
/// <remarks>
/// Unlike ordinary batches, a captured snapshot shares one observation of both stored values and expiry.
/// This does not flush buffered writes or combine storage instances, routes, or slots.
/// </remarks>
public interface IConsistentCounterReadStorage : ICounterStorage {
    /// <summary>The largest supported request in distinct keys.</summary>
    public const int MaxKeys = 64;

    /// <summary>Attempts to capture a single view. The provider must reject unsupported boundaries without a sequential fallback.</summary>
    /// <param name="keys">At most <see cref="MaxKeys"/> distinct initialized physical keys. Empty input is a captured no-op.</param>
    /// <param name="destination">
    /// One slot per input, in input order; null means missing or expired, not a stored zero.
    /// Cancellation, invalid input, or contention leaves all output slots unchanged.
    /// </param>
    /// <param name="cancellationToken">Cancellation before capture leaves the destination unchanged.</param>
    ValueTask<CounterSnapshotStatus> TryReadSnapshotAsync(ReadOnlyMemory<CounterKey> keys,
        Memory<CounterValue?> destination, CancellationToken cancellationToken = default);
}

/// <summary>Whether an explicit snapshot was captured.</summary>
public enum CounterSnapshotStatus {
    /// <summary>The requested snapshot is in the destination.</summary>
    Captured,
    /// <summary>The provider's retry limit was reached without a coherent observation. No results were published.</summary>
    Contended
}
