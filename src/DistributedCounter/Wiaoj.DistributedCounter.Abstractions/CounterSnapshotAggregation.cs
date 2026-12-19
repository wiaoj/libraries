namespace Wiaoj.DistributedCounter;

/// <summary>A resolved counter key together with its authoritative storage instance.</summary>
/// <param name="Storage">The resolved storage instance. All keys in one request must share it.</param>
/// <param name="Key">The initialized physical key used at that boundary.</param>
public readonly record struct CounterAggregateSource(ICounterStorage Storage, CounterKey Key);

/// <summary>Whether an explicit coherent aggregate could be captured.</summary>
public enum CounterAggregateSnapshotStatus {
    /// <summary>The selected storage does not support explicit consistent snapshots.</summary>
    Unsupported,
    /// <summary>The provider did not capture a coherent snapshot within its contention budget.</summary>
    Contended,
    /// <summary>One coherent aggregate is present in the result.</summary>
    Captured
}

/// <summary>Result of requesting an explicit consistent counter aggregate.</summary>
public readonly record struct CounterAggregateSnapshotResult {
    internal CounterAggregateSnapshotResult(CounterAggregateSnapshotStatus status, CounterAggregate? aggregate = null) {
        this.Status = status;
        this.Aggregate = aggregate;
    }

    /// <summary>The outcome of the snapshot request.</summary>
    public CounterAggregateSnapshotStatus Status { get; }

    /// <summary>The aggregate only when the request was captured.</summary>
    public CounterAggregate? Aggregate { get; }
}

/// <summary>Explicit consistent aggregation over one already resolved storage instance.</summary>
public static class CounterSnapshotAggregation {
    /// <summary>The maximum input count, including duplicates, before any provider access.</summary>
    public const int MaxInputs = IConsistentCounterReadStorage.MaxKeys;

    /// <summary>Attempts to summarize one coherent snapshot of explicit physical keys.</summary>
    /// <param name="sources">
    /// At most <see cref="MaxInputs"/> entries from the identical resolved storage instance. Ordinal duplicate
    /// physical keys count once. Empty input is captured with zero statistics without consulting any provider.
    /// </param>
    /// <param name="cancellationToken">Cancels the snapshot and client-side aggregation.</param>
    /// <returns>
    /// Captured statistics, or no aggregate on unsupported or contended snapshots.
    /// Missing or expired counters count as zero.
    /// </returns>
    /// <exception cref="ArgumentException">An entry is incomplete or refers to another storage instance.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The input count exceeds the explicit budget.</exception>
    /// <exception cref="OverflowException">The exact final sum does not fit in a signed 64-bit integer.</exception>
    /// <remarks>
    /// Never falls back to an ordinary batch or scalar reads and does not flush buffered deltas.
    /// Providers must enforce their own physical route or cluster slot boundary.
    /// </remarks>
    public static async ValueTask<CounterAggregateSnapshotResult> TryCaptureAsync(
        ReadOnlyMemory<CounterAggregateSource> sources, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if(sources.Length > MaxInputs) {
            throw new ArgumentOutOfRangeException(nameof(sources), "Too many entries for a consistent aggregate.");
        }
        if(sources.IsEmpty) {
            return new(CounterAggregateSnapshotStatus.Captured, default(CounterAggregate));
        }

        CounterAggregateSource[] captured = sources.ToArray();
        ICounterStorage owner = captured[0].Storage;
        var unique = new HashSet<CounterKey>(captured.Length, CounterKey.OrdinalComparer);
        CounterKey[] requested = new CounterKey[captured.Length];
        int count = 0;
        foreach(CounterAggregateSource source in captured) {
            cancellationToken.ThrowIfCancellationRequested();
            if(source.Storage is null || source.Key.IsEmpty || !ReferenceEquals(owner, source.Storage)) {
                throw new ArgumentException("Every entry requires an initialized key and the same resolved storage instance.",
                    nameof(sources));
            }
            if(unique.Add(source.Key)) requested[count++] = source.Key;
        }

        if(owner is not IConsistentCounterReadStorage snapshot) {
            return new(CounterAggregateSnapshotStatus.Unsupported);
        }

        CounterValue?[] values = new CounterValue?[count];
        CounterSnapshotStatus status = await snapshot.TryReadSnapshotAsync(requested.AsMemory(0, count), values,
            cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if(status == CounterSnapshotStatus.Contended) {
            return new(CounterAggregateSnapshotStatus.Contended);
        }
        if(status != CounterSnapshotStatus.Captured) {
            throw new InvalidOperationException("The storage returned an unrecognized snapshot outcome.");
        }

        Int128 sum = 0;
        long minimum = long.MaxValue;
        long maximum = long.MinValue;
        foreach(CounterValue? value in values) {
            cancellationToken.ThrowIfCancellationRequested();
            long number = value?.Value ?? 0L;
            sum += number;
            minimum = Math.Min(minimum, number);
            maximum = Math.Max(maximum, number);
        }
        CounterAggregate result = new(count, checked((long)sum), minimum, maximum);
        return new(CounterAggregateSnapshotStatus.Captured, result);
    }
}
