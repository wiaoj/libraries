using System.Diagnostics.Metrics;
using System.Reflection;

namespace Wiaoj.DistributedCounter.Diagnostics;

internal static class DistributedCounterMetrics {
    private static readonly string Version =
        typeof(DistributedCounterMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(DistributedCounterMetrics).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly Meter Meter = new("Wiaoj.DistributedCounter", Version);

    private static readonly Counter<long> IncrementsCounter = Meter.CreateCounter<long>(
        "distributed_counter.increments",
        description: "Total number of increment operations requested.");

    private static readonly Counter<long> FlushesCounter = Meter.CreateCounter<long>(
        "distributed_counter.flushes",
        description: "Total number of buffer flush operations triggered.");

    private static readonly Counter<long> UnknownFlushUpdates = Meter.CreateCounter<long>(
        "distributed_counter.flush_unknown_updates",
        description: "Buffered flush updates with no confirmed storage outcome; these are not replayed automatically.");

    private static readonly Histogram<double> FlushDurationHistogram = Meter.CreateHistogram<double>(
        "distributed_counter.flush_duration",
        unit: "ms",
        description: "Duration of flush operations to storage.");

    public static void RecordIncrement(string counterName, string strategy, long amount) {
        IncrementsCounter.Add(amount,
            new KeyValuePair<string, object?>("name", counterName),
            new KeyValuePair<string, object?>("strategy", strategy));
    }

    public static void RecordFlush() {
        FlushesCounter.Add(1);
    }

    public static void RecordUnknownFlushUpdates(long count) {
        UnknownFlushUpdates.Add(count);
    }

    public static void RecordFlushDuration(double ms) {
        FlushDurationHistogram.Record(ms);
    }
}