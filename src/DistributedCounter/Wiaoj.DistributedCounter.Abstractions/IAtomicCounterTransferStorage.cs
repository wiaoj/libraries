using System.Runtime.CompilerServices;
using Wiaoj.Preconditions;

namespace Wiaoj.DistributedCounter;

/// <summary>Optional atomic two-key transfer within one already resolved storage instance.</summary>
/// <remarks>
/// No cross-store or sequential fallback. This is a storage operation, not a lease, receipt or retry protocol.
/// A provider failure or an indeterminate submitted mutation must not be reported as a known rejection.
/// </remarks>
public interface IAtomicCounterTransferStorage : ICounterStorage {
    /// <summary>Debits one live source and credits the destination, or changes neither key nor deadline.</summary>
    /// <remarks>The provider defines its liveness sampling point. InMemory samples its clock once before waiting
    /// for the publication gate; expiry is evaluated at that sample, not at the physical commit.</remarks>
    /// <param name="transfer">Two initialized distinct keys and a strictly positive amount.</param>
    /// <param name="resultDestination">
    /// At least two slots, written in source-then-destination order only on known commit.
    /// The caller must not mutate the destination while the operation is pending.
    /// </param>
    /// <param name="cancellationToken">Pre-commit cancellation preserves state; it is not a promise to undo a submitted write.</param>
    /// <returns>A known committed or rejected result. Source is checked before destination.</returns>
    ValueTask<CounterTransferResult> TryTransferAsync(CounterTransfer transfer,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default);
}

/// <summary>
/// Describes the two sides of a transfer. The source must be present and unexpired and retain its deadline;
/// the destination keeps its live deadline or starts at zero with <see cref="DestinationInitialExpiry"/>.
/// The resulting source must be at least <see cref="SourceMinimum"/>; the optional destination ceiling is inclusive.
/// </summary>
public readonly record struct CounterTransfer {
    private CounterTransfer(CounterKey source, CounterKey destination, long amount, long sourceMinimum,
        long? destinationCeiling, CounterExpiry destinationInitialExpiry) {
        this.Source = source;
        this.Destination = destination;
        this.Amount = amount;
        this.SourceMinimum = sourceMinimum;
        this.DestinationCeiling = destinationCeiling;
        this.DestinationInitialExpiry = destinationInitialExpiry;
    }

    /// <summary>Creates a transfer after checking the invariants every provider relies on.</summary>
    /// <param name="source">The initialized key debited.</param>
    /// <param name="destination">The initialized distinct key credited.</param>
    /// <param name="amount">A strictly positive number of units.</param>
    /// <param name="sourceMinimum">The inclusive floor for the resulting source value.</param>
    /// <param name="destinationCeiling">The optional inclusive ceiling for the resulting destination value.</param>
    /// <param name="destinationInitialExpiry">The expiry installed when the destination is missing or expired.</param>
    /// <exception cref="ArgumentException">A key is uninitialized or both keys are equal.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The amount is not positive.</exception>
    public static CounterTransfer Create(CounterKey source, CounterKey destination, long amount,
        long sourceMinimum = 0, long? destinationCeiling = null, CounterExpiry destinationInitialExpiry = default) {
        Preca.ThrowIf(source.IsEmpty || destination.IsEmpty, static () => new ArgumentException("Transfer keys must be initialized."));
        Preca.ThrowIf(source == destination, static () => new ArgumentException("Transfer keys must be distinct."));
        Preca.ThrowIf(amount <= 0, static () => new ArgumentOutOfRangeException(nameof(amount), "The transfer amount must be positive."));
        return new(source, destination, amount, sourceMinimum, destinationCeiling, destinationInitialExpiry);
    }

    /// <summary>The initialized key debited.</summary>
    public CounterKey Source { get; }
    /// <summary>The initialized distinct key credited.</summary>
    public CounterKey Destination { get; }
    /// <summary>A strictly positive number of units.</summary>
    public long Amount { get; }
    /// <summary>The inclusive floor for the resulting source value.</summary>
    public long SourceMinimum { get; }
    /// <summary>The optional inclusive ceiling for the resulting destination value.</summary>
    public long? DestinationCeiling { get; }
    /// <summary>The expiry installed when the destination is missing or expired.</summary>
    public CounterExpiry DestinationInitialExpiry { get; }
}

/// <summary>A committed transfer or a known pre-commit rejection.</summary>
/// <remarks>The default value is a rejection carrying <see cref="CounterTransferRejectionReason.Unspecified"/>.</remarks>
[Union]
public readonly record struct CounterTransferResult : IUnion {
    private enum Case : byte { Rejected, Committed }

    private readonly Case _case;
    private readonly CounterTransferRejection _rejection;

    /// <summary>Creates a committed result.</summary>
    public CounterTransferResult(CounterTransferApplied committed) {
        this._case = Case.Committed;
        this._rejection = default;
    }

    /// <summary>Creates a known no-write rejection.</summary>
    /// <exception cref="ArgumentException">The rejecting key is not initialized.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The reason is unspecified or undefined.</exception>
    public CounterTransferResult(CounterTransferRejection rejection) {
        if(rejection.Key.IsEmpty)
            throw new ArgumentException("A rejection requires an initialized counter key.", nameof(rejection));
        if(rejection.Reason is CounterTransferRejectionReason.Unspecified || !Enum.IsDefined(rejection.Reason))
            throw new ArgumentOutOfRangeException(nameof(rejection), "A rejection requires a known reason.");
        this._case = Case.Rejected;
        this._rejection = rejection;
    }

    /// <summary>Whether both sides were committed.</summary>
    public bool IsCommitted => this._case == Case.Committed;

    /// <summary>The first denying key on rejection; null when committed.</summary>
    public CounterTransferRejection? Rejection => this._case == Case.Committed ? null : this._rejection;

    /// <summary>Boxed case for untyped consumers. Prefer typed patterns.</summary>
    public object Value => this._case == Case.Committed ? new CounterTransferApplied() : this._rejection;

    /// <summary>Every result has a case, including the default rejection.</summary>
    public bool HasValue => true;

    /// <summary>Extracts the committed case without boxing.</summary>
    public bool TryGetValue(out CounterTransferApplied value) {
        value = default;
        return this._case == Case.Committed;
    }

    /// <summary>Extracts the rejection without boxing.</summary>
    public bool TryGetValue(out CounterTransferRejection value) {
        value = this._case == Case.Committed ? default : this._rejection;
        return this._case == Case.Rejected;
    }
}

/// <summary>Both sides committed; values were written to the caller's destination in source-then-destination order.</summary>
public readonly record struct CounterTransferApplied;

/// <summary>The first input key known to have prevented the transfer.</summary>
/// <remarks>A rejection returned by an operation has an initialized key. The default result's
/// <see cref="CounterTransferRejectionReason.Unspecified"/> rejection has an empty key because no key was examined.</remarks>
public readonly record struct CounterTransferRejection(CounterKey Key, CounterTransferRejectionReason Reason);

/// <summary>Known pre-commit reasons for denying a transfer.</summary>
public enum CounterTransferRejectionReason {
    /// <summary>No cause is known; only the default result carries this value, and the rejection constructor rejects it.</summary>
    Unspecified,
    /// <summary>A resulting value could not be represented as a signed 64-bit integer.</summary>
    Int64Overflow,
    /// <summary>The source key was absent or expired.</summary>
    SourceMissing,
    /// <summary>The resulting source value would be below its minimum.</summary>
    FloorNotMet,
    /// <summary>The resulting destination value would exceed its ceiling.</summary>
    CeilingExceeded
}
