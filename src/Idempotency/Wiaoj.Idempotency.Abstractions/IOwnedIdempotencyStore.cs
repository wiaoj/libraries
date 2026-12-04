namespace Wiaoj.Idempotency;

/// <summary>Outcome of atomically attempting to reserve a key.</summary>
public enum IdempotencyReservationStatus {
    /// <summary>The caller now owns the pending reservation.</summary>
    Acquired,
    /// <summary>Another caller holds an active, unconfirmed reservation.</summary>
    Pending,
    /// <summary>The key is already marked processed.</summary>
    Processed
}

/// <summary>Optional owner-aware reservation support for callers that distinguish pending and processed work.</summary>
public interface IOwnedIdempotencyStore : IIdempotencyStore {
    /// <summary>Atomically reserves an absent or expired key, otherwise returns the existing state.</summary>
    ValueTask<IdempotencyReservationStatus> TryReserveAsync(IdempotencyKey key, Guid owner, TimeSpan window, CancellationToken cancellationToken);

    /// <summary>Removes an active reservation only when its owner matches.</summary>
    ValueTask<bool> TryReleaseAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken);

    /// <summary>Marks an active matching reservation processed, preserving its original expiry.</summary>
    ValueTask<bool> TryCompleteAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken);
}
