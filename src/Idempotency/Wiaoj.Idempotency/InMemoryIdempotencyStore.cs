using System.Collections.Concurrent;

namespace Wiaoj.Idempotency;

/// <summary>
/// Thread-safe in-memory implementation of <see cref="IIdempotencyStore"/> with atomic time-to-live (TTL) expiration window evaluation.
/// </summary>
public sealed class InMemoryIdempotencyStore : IOwnedIdempotencyStore {
    private readonly ConcurrentDictionary<IdempotencyKey, Entry> _entries = new();
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryIdempotencyStore"/> class using the system clock.
    /// </summary>
    public InMemoryIdempotencyStore() : this(TimeProvider.System) {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryIdempotencyStore"/> class with a custom <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">The time provider used to calculate time-to-live expiration windows.</param>
    public InMemoryIdempotencyStore(TimeProvider timeProvider) {
        Preca.ThrowIfNull(timeProvider);
        this._timeProvider = timeProvider;
    }

    /// <inheritdoc/>
    public ValueTask<bool> ContainsAsync(IdempotencyKey key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key.Value);

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        if(this._entries.TryGetValue(key, out Entry existing) && existing.ExpiresAt > now) {
            return ValueTask.FromResult(true);
        }

        return ValueTask.FromResult(false);
    }

    /// <inheritdoc/>
    public ValueTask MarkProcessedAsync(IdempotencyKey key, TimeSpan window, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key.Value);
        Preca.ThrowIfNegativeOrZero(window);

        DateTimeOffset expiresAt = this._timeProvider.GetUtcNow().Add(window);
        this._entries[key] = new Entry(expiresAt, Guid.Empty);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask<bool> TryMarkProcessedAsync(IdempotencyKey key, TimeSpan window, CancellationToken cancellationToken = default) {
        return ValueTask.FromResult(this.TryInsert(key, Guid.Empty, window, cancellationToken) == IdempotencyReservationStatus.Acquired);
    }

    /// <inheritdoc/>
    public ValueTask<IdempotencyReservationStatus> TryReserveAsync(IdempotencyKey key, Guid owner, TimeSpan window, CancellationToken cancellationToken) {
        ValidateOwner(owner);
        return ValueTask.FromResult(this.TryInsert(key, owner, window, cancellationToken));
    }

    /// <inheritdoc/>
    public ValueTask<bool> TryCompleteAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken) {
        ValidateOwner(owner);
        cancellationToken.ThrowIfCancellationRequested();
        Preca.ThrowIfNullOrWhiteSpace(key.Value);
        return ValueTask.FromResult(this._entries.TryGetValue(key, out Entry entry)
            && entry.Owner == owner && entry.ExpiresAt > this._timeProvider.GetUtcNow()
            && this._entries.TryUpdate(key, entry with { Owner = Guid.Empty }, entry));
    }

    /// <inheritdoc/>
    public ValueTask<bool> TryReleaseAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken) {
        ValidateOwner(owner);
        cancellationToken.ThrowIfCancellationRequested();
        Preca.ThrowIfNullOrWhiteSpace(key.Value);
        return ValueTask.FromResult(this._entries.TryGetValue(key, out Entry entry)
            && entry.Owner == owner && entry.ExpiresAt > this._timeProvider.GetUtcNow()
            && this._entries.TryRemove(new KeyValuePair<IdempotencyKey, Entry>(key, entry)));
    }

    private IdempotencyReservationStatus TryInsert(IdempotencyKey key, Guid owner, TimeSpan window, CancellationToken cancellationToken) {
        Preca.ThrowIfNullOrWhiteSpace(key.Value);
        Preca.ThrowIfNegativeOrZero(window);

        while(true) {
            cancellationToken.ThrowIfCancellationRequested();
            DateTimeOffset now = this._timeProvider.GetUtcNow();
            Entry replacement = new(now.Add(window), owner);
            if(this._entries.TryGetValue(key, out Entry existing)) {
                if(existing.ExpiresAt > now) {
                    return existing.Owner == Guid.Empty ? IdempotencyReservationStatus.Processed : IdempotencyReservationStatus.Pending;
                }
                if(this._entries.TryUpdate(key, replacement, existing)) {
                    return IdempotencyReservationStatus.Acquired;
                }
            }
            else if(this._entries.TryAdd(key, replacement)) {
                return IdempotencyReservationStatus.Acquired;
            }
        }
    }

    private static void ValidateOwner(Guid owner) {
        if(owner == Guid.Empty) {
            throw new ArgumentException("A reservation owner cannot be empty.", nameof(owner));
        }
    }

    internal readonly record struct Entry(DateTimeOffset ExpiresAt, Guid Owner);

    /// <summary>
    /// Sweeps and removes all expired idempotency keys from memory to reclaim resources.
    /// </summary>
    /// <returns>The total number of expired keys removed from the store.</returns>
    public int SweepExpired() => SweepExpired(this._entries);

    internal int SweepExpired(IEnumerable<KeyValuePair<IdempotencyKey, Entry>> observedEntries) {
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        int removedCount = 0;

        foreach(KeyValuePair<IdempotencyKey, Entry> kvp in observedEntries) {
            if(kvp.Value.ExpiresAt <= now && this._entries.TryRemove(kvp)) {
                removedCount++;
            }
        }

        return removedCount;
    }


    /// <inheritdoc/>
    public ValueTask RemoveAsync(IdempotencyKey key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key.Value);
        this._entries.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }
}