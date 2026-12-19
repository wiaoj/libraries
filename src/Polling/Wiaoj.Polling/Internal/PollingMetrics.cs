using System.Reflection;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Wiaoj.Polling.Internal;

internal sealed class PollingMetrics : IDisposable {
    private static readonly string Version =
        typeof(PollingMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(PollingMetrics).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    private readonly Meter _meter = new(PollingTelemetry.MeterName, Version);
    private readonly ActivitySource _activitySource = new(PollingTelemetry.ActivitySourceName, Version);

    private readonly Counter<long> _ticks;
    private readonly Histogram<double> _tickDurationMs;
    private readonly Counter<long> _itemsDispatched;
    private readonly Counter<long> _itemsClaimSkipped;
    private readonly Counter<long> _itemsFailed;

    public PollingMetrics() {
        _ticks = _meter.CreateCounter<long>(
            "wiaoj.polling.ticks",
            unit: "{tick}",
            description: "Total number of poll ticks executed.");

        _tickDurationMs = _meter.CreateHistogram<double>(
            "wiaoj.polling.tick.duration",
            unit: "ms",
            description: "Duration of poll ticks in milliseconds.");

        _itemsDispatched = _meter.CreateCounter<long>(
            "wiaoj.polling.items.dispatched",
            unit: "{item}",
            description: "Total number of items successfully handled.");

        _itemsClaimSkipped = _meter.CreateCounter<long>(
            "wiaoj.polling.items.claim_skipped",
            unit: "{item}",
            description: "Total number of items skipped because claim returned false.");

        _itemsFailed = _meter.CreateCounter<long>(
            "wiaoj.polling.items.failed",
            unit: "{item}",
            description: "Total number of items that failed during processing.");
    }

    public void BindRunners(IReadOnlyCollection<PollRunner> runners) {
        _meter.CreateObservableGauge(
            "wiaoj.polling.leader",
            () => ObserveLeaders(runners),
            description: "1 if the runner currently holds leadership, otherwise 0.");

        _meter.CreateObservableGauge(
            "wiaoj.polling.heap.count",
            () => ObserveHeapCounts(runners),
            unit: "{item}",
            description: "Number of scheduled items buffered in memory.");

        _meter.CreateObservableGauge(
            "wiaoj.polling.inflight.count",
            () => ObserveInflightCounts(runners),
            unit: "{item}",
            description: "Number of items currently executing.");
    }

    public Activity? StartTickActivity(string pollerName) {
        if(!_activitySource.HasListeners()) return null;
        Activity? activity = _activitySource.StartActivity("Wiaoj.Polling.Tick", ActivityKind.Internal);
        activity?.SetTag("polling.name", pollerName);
        return activity;
    }

    public Activity? StartItemActivity(string pollerName, object key) {
        if(!_activitySource.HasListeners()) return null;
        Activity? activity = _activitySource.StartActivity("Wiaoj.Polling.Item", ActivityKind.Internal);
        activity?.SetTag("polling.name", pollerName);
        activity?.SetTag("polling.item.key", key.ToString());
        return activity;
    }

    public void RecordTick(string pollerName, string resultKind, double durationMs) {
        TagList tags = new() {
            { "polling.name", pollerName },
            { "result", resultKind }
        };
        _ticks.Add(1, tags);
        _tickDurationMs.Record(durationMs, tags);
    }

    public void RecordItemDispatched(string pollerName) {
        _itemsDispatched.Add(1, new KeyValuePair<string, object?>("polling.name", pollerName));
    }

    public void RecordItemClaimSkipped(string pollerName) {
        _itemsClaimSkipped.Add(1, new KeyValuePair<string, object?>("polling.name", pollerName));
    }

    public void RecordItemFailed(string pollerName) {
        _itemsFailed.Add(1, new KeyValuePair<string, object?>("polling.name", pollerName));
    }

    private static IEnumerable<Measurement<int>> ObserveLeaders(IReadOnlyCollection<PollRunner> runners) {
        foreach(PollRunner runner in runners) {
            (string name, bool isLeader, _, _) = runner.GetMetricsSnapshot();
            yield return new Measurement<int>(isLeader ? 1 : 0, new KeyValuePair<string, object?>("polling.name", name));
        }
    }

    private static IEnumerable<Measurement<int>> ObserveHeapCounts(IReadOnlyCollection<PollRunner> runners) {
        foreach(PollRunner runner in runners) {
            (string name, _, int? heapCount, _) = runner.GetMetricsSnapshot();
            if(heapCount is { } count)
                yield return new Measurement<int>(count, new KeyValuePair<string, object?>("polling.name", name));
        }
    }

    private static IEnumerable<Measurement<int>> ObserveInflightCounts(IReadOnlyCollection<PollRunner> runners) {
        foreach(PollRunner runner in runners) {
            (string name, _, _, int? inflightCount) = runner.GetMetricsSnapshot();
            if(inflightCount is { } count)
                yield return new Measurement<int>(count, new KeyValuePair<string, object?>("polling.name", name));
        }
    }

    public void Dispose() {
        _meter.Dispose();
        _activitySource.Dispose();
    }
}
