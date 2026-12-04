namespace Wiaoj.DistributedCounter;

/// <summary>
/// Optionally reports the outcome of each buffered update independently, including after a partial failure.
/// </summary>
public interface ICounterBatchOutcomeStorage : ICounterStorage {
    /// <summary>
    /// Writes one outcome for each update. An unwritten slot is ambiguous, never a retry signal.
    /// Providers must not access either buffer after this method returns or throws.
    /// </summary>
    /// <param name="updates">The updates in submission order.</param>
    /// <param name="outcomes">A destination at least as long as <paramref name="updates"/>.</param>
    /// <param name="cancellationToken">Cancellation of work not yet submitted. Submitted operations may still commit.</param>
    ValueTask BatchIncrementWithOutcomesAsync(
        ReadOnlyMemory<CounterUpdate> updates,
        Memory<CounterBatchOutcome> outcomes,
        CancellationToken cancellationToken);
}

/// <summary>The status of an individual storage mutation.</summary>
public enum CounterBatchOutcomeStatus {
    /// <summary>The provider cannot confirm whether the update was applied.</summary>
    Unknown,
    /// <summary>The provider confirmed the update and returned its new value.</summary>
    Applied,
    /// <summary>The provider confirmed that neither the value nor the expiration was changed.</summary>
    NotApplied
}

/// <summary>The storage outcome and, when applied, the resulting counter value.</summary>
/// <param name="Status">Whether the provider can confirm application or non-application.</param>
/// <param name="Value">The resulting counter value, valid only for an applied update.</param>
public readonly record struct CounterBatchOutcome(CounterBatchOutcomeStatus Status, long Value);
