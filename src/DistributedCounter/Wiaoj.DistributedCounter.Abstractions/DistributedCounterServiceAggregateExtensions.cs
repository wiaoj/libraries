using Wiaoj.Preconditions;

namespace Wiaoj.DistributedCounter;

/// <summary>Client-side operations over batched counter reads.</summary>
public static class DistributedCounterServiceAggregateExtensions {
    /// <summary>Reads the requested counters in a batch and computes their sum, minimum and maximum.</summary>
    /// <param name="service">The counter service that resolves storage for each counter name.</param>
    /// <param name="counterNames">Explicit counter names. Exact ordinal duplicates count once.</param>
    /// <param name="cancellationToken">Cancels enumeration, the batched read, and aggregation.</param>
    /// <returns>The aggregate. Missing counters count as zero; empty input does not access storage.</returns>
    /// <exception cref="ArgumentException">A name is null, empty, or whitespace.</exception>
    /// <exception cref="OverflowException">The exact sum does not fit in a signed 64-bit integer.</exception>
    /// <remarks>
    /// This has the same consistency and routing as <see cref="IDistributedCounterService.GetValuesAsync"/>.
    /// It does not request an atomic snapshot or flush local buffered deltas. Existing storage implementations
    /// decide how to batch physical keys, including across storage registrations or Redis Cluster slots.
    /// </remarks>
    public static async ValueTask<CounterAggregate> GetAggregateAsync(
        this IDistributedCounterService service, IEnumerable<string> counterNames, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(service);
        Preca.ThrowIfNull(counterNames);
        cancellationToken.ThrowIfCancellationRequested();

        HashSet<string> names = new(StringComparer.Ordinal);
        foreach(string name in counterNames) {
            cancellationToken.ThrowIfCancellationRequested();
            Preca.ThrowIfNullOrWhiteSpace(name);
            names.Add(name);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if(names.Count == 0)
            return default;

        CounterValueCollection values = await service.GetValuesAsync(names, cancellationToken).ConfigureAwait(false);
        // A HashSet has at most Int32.MaxValue entries, so their Int64 sum always fits Int128.
        Int128 sum = 0;
        long minimum = long.MaxValue;
        long maximum = long.MinValue;
        foreach(string name in names) {
            cancellationToken.ThrowIfCancellationRequested();
            long value = values[name].Value;
            sum += value;
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }
        return new(names.Count, checked((long)sum), minimum, maximum);
    }
}
