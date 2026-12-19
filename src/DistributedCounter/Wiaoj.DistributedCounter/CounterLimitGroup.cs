using Wiaoj.DistributedCounter.Internal;

namespace Wiaoj.DistributedCounter;

/// <summary>Describes one named, scoped counter charge before resolving its physical route.</summary>
/// <param name="Factory">The built-in counter factory that already owns the counter's route.</param>
/// <param name="Name">The configured counter name.</param>
/// <param name="Key">The identity within the configured counter.</param>
/// <param name="Amount">Signed change to the current value.</param>
/// <param name="Ceiling">Inclusive upper bound for the resulting value.</param>
/// <param name="Expiry">Expiration to install on a missing or expired counter.</param>
public readonly record struct CounterLimitTarget(IDistributedCounterFactory Factory, string Name, string Key,
    long Amount, long Ceiling, CounterExpiry Expiry);

/// <summary>Resolves one explicit group of immediate counters for submission to a single atomic provider instance.</summary>
public sealed class CounterLimitGroup {
    private readonly IAtomicCounterGroupLimitStorage _storage;
    private readonly CounterLimitUpdate[] _updates;

    private CounterLimitGroup(IAtomicCounterGroupLimitStorage storage, CounterLimitUpdate[] updates) {
        this._storage = storage;
        this._updates = updates;
    }

    /// <summary>
    /// Resolves the same cached immediate counters as scalar calls, without reading, charging or initializing their balances.
    /// Rejects custom factories, buffered counters, incompatible storage, mixed instances and duplicate resolved keys.
    /// </summary>
    /// <param name="targets">A nonempty collection of at most 64 configured counter targets.</param>
    /// <param name="cancellationToken">Cancels preparation before submission.</param>
    /// <returns>An immutable plan using the resolved provider and keys.</returns>
    public static CounterLimitGroup Prepare(ReadOnlySpan<CounterLimitTarget> targets, CancellationToken cancellationToken = default) {
        if(targets.IsEmpty || targets.Length > IAtomicCounterIncrementStorage.MaxKeys)
            throw new ArgumentOutOfRangeException(nameof(targets), "An atomic group requires between 1 and 64 counters.");
        cancellationToken.ThrowIfCancellationRequested();
        foreach(CounterLimitTarget target in targets) {
            ArgumentException.ThrowIfNullOrWhiteSpace(target.Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(target.Key);
            if(target.Factory is not DistributedCounterFactory)
                throw new NotSupportedException("Atomic groups require the built-in counter factory.");
        }

        IAtomicCounterGroupLimitStorage? storage = null;
        CounterLimitUpdate[] updates = new CounterLimitUpdate[targets.Length];
        HashSet<CounterKey> keys = [with(targets.Length)];
        for(int i = 0; i < targets.Length; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            CounterLimitTarget target = targets[i];
            if(target.Factory.Create(target.Name, target.Key) is not ImmediateDistributedCounter counter)
                throw new NotSupportedException("Atomic groups require immediate counters; buffered deltas cannot be included.");
            if(counter.Key.IsEmpty || !keys.Add(counter.Key))
                throw new ArgumentException("Atomic groups require distinct, initialized physical keys.", nameof(targets));
            // The legacy cache is shared by physical key. A warm alias must not lend
            // its immediate strategy or provider to a different logical registration.
            if(!string.Equals(counter.RegistrationName, target.Name, StringComparison.Ordinal))
                throw new NotSupportedException("A resolved counter key already belongs to another registration.");
            if(counter.Storage is not IAtomicCounterGroupLimitStorage candidate)
                throw new NotSupportedException("The selected counter provider does not support atomic groups.");
            if(storage is not null && !ReferenceEquals(storage, candidate))
                throw new NotSupportedException("All atomic charges must resolve to the same counter storage instance.");
            storage = candidate;
            updates[i] = new(counter.Key, target.Amount, target.Ceiling, target.Expiry);
        }

        return new CounterLimitGroup(storage!, updates);
    }

    /// <summary>Submits one group operation per call, without an internal retry.</summary>
    /// <remarks>The plan may be reused for a new operation. A provider exception is not proof of no write.</remarks>
    /// <param name="resultDestination">One output slot per target, written in input order only on commit.</param>
    /// <param name="cancellationToken">Cancellation observed before the provider's commit boundary prevents a write.</param>
    /// <returns>The selected provider's known atomic group decision.</returns>
    public ValueTask<CounterGroupLimitResult> TryIncrementAsync(Memory<CounterValue> resultDestination,
        CancellationToken cancellationToken = default) {
        return this._storage.TryIncrementAtomicallyAsync(this._updates, resultDestination, cancellationToken);
    }

    /// <summary>Finds the original input position of a rejecting physical key, or -1 if it was not submitted.</summary>
    /// <param name="key">The resolved key reported by the provider.</param>
    /// <returns>The zero-based position, or -1.</returns>
    public int IndexOf(CounterKey key) {
        for(int i = 0; i < this._updates.Length; i++) {
            if(this._updates[i].Key.Equals(key)) return i;
        }
        return -1;
    }
}
