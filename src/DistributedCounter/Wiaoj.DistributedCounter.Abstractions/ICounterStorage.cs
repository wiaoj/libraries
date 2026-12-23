namespace Wiaoj.DistributedCounter;
/// <summary>
/// Defines the low-level contract for distributed storage providers.
/// Implementations must ensure atomic operations.
/// </summary>
public interface ICounterStorage {
    /// <summary>
    /// Atomically increments a counter. A new key receives the requested expiration; an existing key keeps
    /// its current expiration policy.
    /// An unrepresentable signed 64-bit sum faults without changing that key or its expiration.
    /// </summary>
    ValueTask<CounterValue> AtomicIncrementAsync(
        CounterKey key,
        long amount,
        CounterExpiry expiry,
        CancellationToken cancellationToken);

    /// <summary>
    /// Attempts to increment a counter only if the resulting signed 64-bit value is representable and does not exceed the limit.
    /// Rejection does not change the key or its expiration.
    /// </summary>
    ValueTask<CounterLimitResult> TryIncrementAsync(
        CounterKey key,
        long amount,
        long limit,
        CounterExpiry expiry,
        CancellationToken cancellationToken);

    /// <summary>
    /// Attempts to decrement a counter only if the resulting signed 64-bit value is representable and does not fall below the minimum limit.
    /// Rejection does not change the key or its expiration.
    /// </summary>
    ValueTask<CounterLimitResult> TryDecrementAsync(
        CounterKey key,
        long amount,
        long minLimit,
        CounterExpiry expiry,
        CancellationToken cancellationToken);

    /// <summary>
    /// Atomically compares the counter's current value with an expected value, and if they match, replaces it with a new value and expiry.
    /// </summary>
    /// <param name="key">The counter key to inspect and update.</param>
    /// <param name="expectedValue">The value that is expected to be in storage.</param>
    /// <param name="newValue">The value to set if the current value matches the expected value.</param>
    /// <param name="expiry">The expiration policy to apply upon successful replacement.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> if the value was successfully replaced; otherwise, <see langword="false"/>.</returns>
    ValueTask<bool> TryCompareExchangeAsync(
        CounterKey key,
        CounterValue expectedValue,
        CounterValue newValue,
        CounterExpiry expiry,
        CancellationToken cancellationToken);

    /// <summary>
    /// Retrieves the current value of a counter from storage.
    /// </summary>
    ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Retrieves the remaining time-to-live for a counter key.
    /// </summary>
    /// <param name="key">The counter key to inspect.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>
    /// The remaining TTL, or <see langword="null"/> when the key does not exist, has already
    /// expired, or was stored with <see cref="CounterExpiry.Infinite"/>.
    /// </returns>
    ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Retrieves multiple counter values in a single batch request.
    /// </summary>
    ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(
        IEnumerable<CounterKey> keys,
        CancellationToken cancellationToken);

    /// <summary>
    /// Retrieves multiple counter values and fills the destination memory span.
    /// </summary>
    ValueTask GetManyAsync(
        ReadOnlyMemory<CounterKey> keys,
        Memory<CounterValue> destination,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a counter from the storage.
    /// </summary>
    ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Overwrites a counter with a specific value and expiration.
    /// </summary>
    ValueTask SetAsync(
        CounterKey key,
        CounterValue value,
        CounterExpiry expiry,
        CancellationToken cancellationToken);

    /// <summary>
    /// Flushes counter updates to storage. Each update is atomic but the batch is not a transaction.
    /// On failure some other updates may already be committed; do not blindly retry the batch or read the result destination.
    /// </summary>
    ValueTask BatchIncrementAsync(
        ReadOnlyMemory<CounterUpdate> updates,
        Memory<long> resultDestination,
        CancellationToken cancellationToken);
}

/// <summary>
/// Represents a single increment/decrement operation within a batch.
/// </summary>
public readonly record struct CounterUpdate(CounterKey Key, long Amount, CounterExpiry Expiry);