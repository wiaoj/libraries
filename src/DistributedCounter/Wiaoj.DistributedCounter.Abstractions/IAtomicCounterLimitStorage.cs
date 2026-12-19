namespace Wiaoj.DistributedCounter;

/// <summary>Optional capability to apply a group of ceiling-checked increments within one storage instance.</summary>
/// <remarks>
/// All keys must already be resolved to the same physical provider boundary. A provider or routing layer
/// that cannot guarantee the whole request must reject it without writes; never fall back to per-key calls.
/// </remarks>
public interface IAtomicCounterLimitStorage : ICounterStorage {
    /// <summary>
    /// Applies all increments together only when every result fits Int64 and is less than or equal to its ceiling.
    /// The first failing key in input order is returned as a known no-write rejection. Existing live counters keep
    /// their deadline; missing or expired counters start at zero and use the requested expiry.
    /// </summary>
    /// <param name="updates">
    /// At most <see cref="IAtomicCounterIncrementStorage.MaxKeys"/> distinct initialized keys. Signed deltas,
    /// including zero, are accepted. An existing value above its ceiling can be admitted only if its result
    /// satisfies the ceiling; empty input is an admitted no-op. Invalid shape or an unrepresentable new expiry throws.
    /// </param>
    /// <param name="resultDestination">
    /// One output per input, written in input order only on commit. Rejection leaves the entire destination unchanged.
    /// The caller must not mutate either buffer while the operation is pending.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation before commit leaves values and output unchanged. A provider must not represent an
    /// indeterminate submitted mutation as a known no-write rejection, including after cancellation.
    /// </param>
    /// <returns>A known admission or rejection. Provider failures are not quota rejections.</returns>
    ValueTask<CounterGroupLimitResult> TryIncrementAtomicallyAsync(ReadOnlyMemory<CounterLimitUpdate> updates,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default);
}

/// <summary>A signed increment and inclusive result ceiling for one resolved physical key.</summary>
public readonly record struct CounterLimitUpdate(CounterKey Key, long Amount, long Ceiling, CounterExpiry Expiry);

/// <summary>Outcome of a group limit decision; a null rejection denotes a committed or empty group.</summary>
public readonly record struct CounterGroupLimitResult(CounterGroupLimitRejection? Rejection) {
    /// <summary>Whether every requested update was admitted.</summary>
    public bool IsAllowed => Rejection is null;
}

/// <summary>The first input key known to have prevented all writes in a group.</summary>
public readonly record struct CounterGroupLimitRejection(CounterKey Key, CounterGroupLimitRejectionReason Reason);

/// <summary>Known pre-commit reasons for denying an atomic group.</summary>
public enum CounterGroupLimitRejectionReason {
    /// <summary>The resulting value could not be represented as a signed 64-bit integer.</summary>
    Int64Overflow,
    /// <summary>The resulting value would exceed the configured ceiling.</summary>
    CeilingExceeded,
    /// <summary>A transfer's resulting source value would be below its minimum.</summary>
    FloorNotMet,
    /// <summary>A transfer's source key was absent or expired.</summary>
    SourceMissing
}
