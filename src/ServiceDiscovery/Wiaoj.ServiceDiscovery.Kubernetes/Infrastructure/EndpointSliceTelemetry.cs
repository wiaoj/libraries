using System.Diagnostics.Metrics;

namespace Wiaoj.ServiceDiscovery.Kubernetes;

internal enum ObservationLoss {
    Unauthenticated,
    Forbidden,
    CursorExpired,
    Throttled,
    Timeout,
    Identity,
    InvalidObservation,
    Transport,
    ApiRejected,
    StreamEnded
}

internal static class EndpointSliceTelemetry {
    private static readonly Meter Meter = new("Wiaoj.ServiceDiscovery.Kubernetes");
    private static readonly Counter<long> Withdrawals = Meter.CreateCounter<long>("service_discovery.kubernetes.withdrawals");
    private static readonly Counter<long> Lists = Meter.CreateCounter<long>("service_discovery.kubernetes.lists");
    private static readonly Counter<long> Watches = Meter.CreateCounter<long>("service_discovery.kubernetes.watch_attempts");
    private static readonly Histogram<double> ListDuration = Meter.CreateHistogram<double>("service_discovery.kubernetes.list_duration", "s");
    private static readonly Histogram<double> ListLease = Meter.CreateHistogram<double>("service_discovery.kubernetes.list_lease_remaining", "s");

    internal static void Withdrawn(ObservationLoss reason) => Withdrawals.Add(1, new KeyValuePair<string, object?>("reason", reason switch {
        ObservationLoss.Unauthenticated => "unauthenticated",
        ObservationLoss.Forbidden => "forbidden",
        ObservationLoss.CursorExpired => "cursor_expired",
        ObservationLoss.Throttled => "throttled",
        ObservationLoss.Timeout => "timeout",
        ObservationLoss.Identity => "identity",
        ObservationLoss.InvalidObservation => "invalid_observation",
        ObservationLoss.Transport => "transport",
        ObservationLoss.ApiRejected => "api_rejected",
        _ => "stream_ended"
    }));

    internal static void WatchOpened() => Watches.Add(1);

    internal static void ListCompleted(EndpointSnapshot snapshot, TimeSpan elapsed) {
        Lists.Add(1);
        ListDuration.Record(elapsed.TotalSeconds);
        ListLease.Record((snapshot.ValidUntil - snapshot.ObservedAt).TotalSeconds);
    }
}
