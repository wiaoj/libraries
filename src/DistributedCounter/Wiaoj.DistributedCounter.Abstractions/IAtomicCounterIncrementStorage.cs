namespace Wiaoj.DistributedCounter;

/// <summary>Optional capability for applying bounded multi-key increments within one storage instance.</summary>
/// <remarks>
/// Keys are already resolved physical storage keys. This interface does not route across stores,
/// fall back to a sequential batch, enforce ceilings, or provide persistence guarantees.
/// Callers must check that their concrete provider implements this capability.
/// </remarks>
public interface IAtomicCounterIncrementStorage : ICounterStorage {
    /// <summary>Maximum number of distinct keys accepted in one operation.</summary>
    public const int MaxKeys = 64;

    /// <summary>
    /// Applies all increments in one provider transaction and writes results in input order.
    /// Empty input is a no-op. Duplicate or empty keys, a short destination, an unrepresentable new expiration
    /// or Int64 overflow are rejected before any counter changes. Signed deltas including zero are
    /// allowed. Live counters keep their existing expiration; missing or expired counters start
    /// at zero and use the requested expiration. Do not modify the supplied memory while awaiting.
    /// </summary>
    /// <param name="updates">The resolved keys, signed increments and initial expirations.</param>
    /// <param name="resultDestination">Storage for the committed values, in input order.</param>
    /// <param name="cancellationToken">Cancellation observed before the commit boundary leaves values and output unchanged; waiting for a synchronous storage gate need not be interruptible.</param>
    ValueTask IncrementAtomicallyAsync(ReadOnlyMemory<CounterUpdate> updates,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default);
}
