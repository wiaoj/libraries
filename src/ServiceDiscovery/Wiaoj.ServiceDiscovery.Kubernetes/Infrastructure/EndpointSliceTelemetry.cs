using System.Reflection;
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
    private const string Prefix = "service_discovery.kubernetes.";
    private static readonly long[] WithdrawalCounts = new long[(int)ObservationLoss.StreamEnded + 1];
    private static readonly TaskCompletionSource Registration = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly string Version =
        typeof(EndpointSliceTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(EndpointSliceTelemetry).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    private static readonly Meter Meter = new("Wiaoj.ServiceDiscovery.Kubernetes", Version);
    private static int _registrationQueued;
    private static long _lists;
    private static long _watches;
    private static ListSample? _latestList;

    internal static void Withdrawn(ObservationLoss reason) {
        Interlocked.Increment(ref WithdrawalCounts[(int)reason]);
        EnsureRegistration();
    }

    internal static void WatchOpened() {
        Interlocked.Increment(ref _watches);
        EnsureRegistration();
    }

    internal static void ListCompleted(EndpointSnapshot snapshot, TimeSpan elapsed) {
        Volatile.Write(ref _latestList, new(snapshot.ObservedAt.ToUnixTimeMilliseconds() / 1000d,
            elapsed.TotalSeconds, (snapshot.ValidUntil - snapshot.ObservedAt).TotalSeconds));
        Interlocked.Increment(ref _lists);
        EnsureRegistration();
    }

    internal static Task WaitForRegistrationAsync() {
        EnsureRegistration();
        return Registration.Task;
    }

    private static void EnsureRegistration() {
        if(Volatile.Read(ref _registrationQueued) != 0 || Interlocked.Exchange(ref _registrationQueued, 1) != 0)
            return;

        // MeterListener can invoke arbitrary application code synchronously during registration and
        // collection. Discovery never runs that code, and it does not queue a worker per event.
        try {
            if(!ThreadPool.UnsafeQueueUserWorkItem(static (int _) => RegisterInstruments(), 0, preferLocal: false))
                Registration.TrySetResult();
        }
        catch(Exception) {
            Registration.TrySetResult();
        }
    }

    private static void RegisterInstruments() {
        try {
            TryRegister(static () => Meter.CreateObservableCounter<long>(Prefix + "withdrawals", ObserveWithdrawals));
            TryRegister(static () => Meter.CreateObservableCounter<long>(Prefix + "lists", static () => Volatile.Read(ref _lists)));
            TryRegister(static () => Meter.CreateObservableCounter<long>(Prefix + "watch_attempts", static () => Volatile.Read(ref _watches)));
            TryRegister(static () => Meter.CreateObservableGauge<double>(Prefix + "latest_list_at",
                static () => ObserveLatestList(static sample => sample.At), "s"));
            TryRegister(static () => Meter.CreateObservableGauge<double>(Prefix + "latest_list_duration",
                static () => ObserveLatestList(static sample => sample.Duration), "s"));
            TryRegister(static () => Meter.CreateObservableGauge<double>(Prefix + "latest_list_lease_remaining",
                static () => ObserveLatestList(static sample => sample.Remaining), "s"));
        }
        finally {
            Registration.TrySetResult();
        }
    }

    private static void TryRegister(Action register) {
        try { register(); }
        catch(Exception) {
            // Optional diagnostics cannot stop discovery or suppress other instruments.
        }
    }

    private static IEnumerable<Measurement<long>> ObserveWithdrawals() {
        for(int i = 0; i < WithdrawalCounts.Length; i++) {
            long count = Volatile.Read(ref WithdrawalCounts[i]);
            if(count != 0)
                yield return new Measurement<long>(count, new KeyValuePair<string, object?>("reason", ReasonTag((ObservationLoss)i)));
        }
    }

    private static IEnumerable<Measurement<double>> ObserveLatestList(Func<ListSample, double> select) {
        if(Volatile.Read(ref _latestList) is { } sample)
            yield return new Measurement<double>(select(sample));
    }

    private static string ReasonTag(ObservationLoss reason) => reason switch {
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
    };

    private sealed record ListSample(double At, double Duration, double Remaining);
}
