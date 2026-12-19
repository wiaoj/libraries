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
    ValueTask<CounterGroupLimitResult> TryTransferAsync(CounterTransfer transfer,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default);
}

/// <summary>
/// Describes the two sides of a transfer. The source must be present and unexpired and retain its deadline;
/// the destination keeps its live deadline or starts at zero with <paramref name="DestinationInitialExpiry"/>.
/// The resulting source must be at least <paramref name="SourceMinimum"/>; the optional destination ceiling is inclusive.
/// </summary>
public readonly record struct CounterTransfer(CounterKey Source, CounterKey Destination, long Amount,
    long SourceMinimum, long? DestinationCeiling, CounterExpiry DestinationInitialExpiry);
