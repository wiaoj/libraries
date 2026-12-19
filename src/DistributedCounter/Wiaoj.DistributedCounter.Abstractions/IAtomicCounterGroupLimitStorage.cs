using System.Runtime.CompilerServices;

namespace Wiaoj.DistributedCounter;

/// <summary>Optional capability to apply a group of ceiling-checked increments within one storage instance.</summary>
/// <remarks>
/// <see cref="ICounterStorage"/> already requires every single-key operation to be atomic. This capability is
/// the stronger cross-key guarantee: every update in the group commits or none does. All keys must already be
/// resolved to the same physical provider boundary. A provider or routing layer that cannot guarantee the whole
/// request must reject it without writes; never fall back to per-key calls.
/// </remarks>
public interface IAtomicCounterGroupLimitStorage : ICounterStorage {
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

/// <summary>An applied group or a known pre-commit rejection.</summary>
/// <remarks>The default value is a rejection carrying <see cref="CounterGroupLimitRejectionReason.Unspecified"/>.</remarks>
[Union]
public readonly record struct CounterGroupLimitResult : IUnion {
    private enum Case : byte { Rejected, Applied }

    private readonly Case _case;
    private readonly CounterGroupLimitRejection _rejection;

    /// <summary>Creates an applied result; an empty group is an applied no-op.</summary>
    public CounterGroupLimitResult(CounterGroupLimitApplied applied) {
        this._case = Case.Applied;
        this._rejection = default;
    }

    /// <summary>Creates a known no-write rejection.</summary>
    /// <exception cref="ArgumentException">The rejecting key is not initialized.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The reason is unspecified or undefined.</exception>
    public CounterGroupLimitResult(CounterGroupLimitRejection rejection) {
        if(rejection.Key.IsEmpty)
            throw new ArgumentException("A rejection requires an initialized counter key.", nameof(rejection));
        if(rejection.Reason is CounterGroupLimitRejectionReason.Unspecified || !Enum.IsDefined(rejection.Reason))
            throw new ArgumentOutOfRangeException(nameof(rejection), "A rejection requires a known reason.");
        this._case = Case.Rejected;
        this._rejection = rejection;
    }

    /// <summary>Whether every requested update was admitted.</summary>
    public bool IsAllowed => this._case == Case.Applied;

    /// <summary>The first denying key on rejection; null when applied.</summary>
    public CounterGroupLimitRejection? Rejection => this._case == Case.Applied ? null : this._rejection;

    /// <summary>Boxed case for untyped consumers. Prefer typed patterns.</summary>
    public object Value => this._case == Case.Applied ? new CounterGroupLimitApplied() : this._rejection;

    /// <summary>Every result has a case, including the default rejection.</summary>
    public bool HasValue => true;

    /// <summary>Extracts the applied case without boxing.</summary>
    public bool TryGetValue(out CounterGroupLimitApplied value) {
        value = default;
        return this._case == Case.Applied;
    }

    /// <summary>Extracts the rejection without boxing.</summary>
    public bool TryGetValue(out CounterGroupLimitRejection value) {
        value = this._case == Case.Applied ? default : this._rejection;
        return this._case == Case.Rejected;
    }
}

/// <summary>The group committed; for an empty request this is an applied no-op.</summary>
public readonly record struct CounterGroupLimitApplied;

/// <summary>The first input key known to have prevented all writes in a group.</summary>
/// <remarks>A rejection returned by an operation has an initialized key. The default result's
/// <see cref="CounterGroupLimitRejectionReason.Unspecified"/> rejection has an empty key because no key was examined.</remarks>
public readonly record struct CounterGroupLimitRejection(CounterKey Key, CounterGroupLimitRejectionReason Reason);

/// <summary>Known pre-commit reasons for denying an atomic group.</summary>
public enum CounterGroupLimitRejectionReason {
    /// <summary>No cause is known; only the default result carries this value, and the rejection constructor rejects it.</summary>
    Unspecified,
    /// <summary>The resulting value could not be represented as a signed 64-bit integer.</summary>
    Int64Overflow,
    /// <summary>The resulting value would exceed the configured ceiling.</summary>
    CeilingExceeded
}
