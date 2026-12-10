using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wiaoj.LoadBalancing.Internal;

internal static partial class LoadBalancingInstrumentation {
    internal const string Name = "Wiaoj.LoadBalancing";
    private static readonly ActivitySource Source = new(Name);
    private static readonly Meter Meter = new(Name);
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>("wiaoj.load_balancing.selection.attempts", "{attempt}");
    private static readonly Counter<long> Exclusions = Meter.CreateCounter<long>("wiaoj.load_balancing.selection.exclusions", "{endpoint}");
    private static long _activeLeaseCount;
    private static readonly ObservableGauge<long> Active = Meter.CreateObservableGauge<long>(
        "wiaoj.load_balancing.leases.active", static () => Volatile.Read(ref _activeLeaseCount), "{lease}");
    private static readonly Counter<long> LeaseEvents = Meter.CreateCounter<long>("wiaoj.load_balancing.leases.events", "{lease}");
    private static readonly Histogram<double> LeaseDuration = Meter.CreateHistogram<double>("wiaoj.load_balancing.leases.duration", "s");
    private static readonly Counter<long> Transitions = Meter.CreateCounter<long>("wiaoj.load_balancing.endpoint.transitions", "{transition}");
    private static readonly Counter<long> Coalescing = Meter.CreateCounter<long>("wiaoj.load_balancing.coalescing.events", "{event}");

    internal static ILogger Logger(ILoggerFactory? factory) {
        if(factory is null)
            return NullLogger.Instance;
        try {
            return factory.CreateLogger(Name);
        } catch(Exception) {
            // An optional telemetry provider must not prevent resolving the selector.
            return NullLogger.Instance;
        }
    }

    internal static Activity? StartSelection() => Start("load_balancing.select");
    internal static Activity? StartCoalescedWork() => Start("load_balancing.coalesced_work");

    private static Activity? Start(string operation) {
        try {
            return Source.StartActivity(operation, ActivityKind.Internal);
        } catch(Exception) {
            return null;
        }
    }

    internal static void Stop(Activity? activity) {
        try {
            activity?.Dispose();
        } catch(Exception) {
            // Do not let a host's activity listener alter the library outcome.
        }
    }

    internal static void ReportSelection(ILogger logger, Activity? activity, in LoadBalancingDecision decision, bool internalInvariantFailure) {
        if(activity is null && logger == NullLogger.Instance && !Attempts.Enabled && !Exclusions.Enabled)
            return;
        string reason = decision.Reason.ToString();
        try {
            activity?.SetTag("load_balancing.outcome", reason);
            activity?.SetTag("load_balancing.eligible", decision.Eligible);
            activity?.SetTag("load_balancing.excluded", decision.Excluded);
            if(internalInvariantFailure) {
                activity?.SetStatus(ActivityStatusCode.Error);
                if(logger != NullLogger.Instance)
                    SelectionInvariantFailed(logger);
            } else if(logger != NullLogger.Instance) {
                SelectionDecision(logger, reason, decision.Eligible, decision.Excluded);
            }
        } catch(Exception) {
            // Diagnostics have no effect on admission or on lease ownership.
        }

        Count(Attempts, 1, "reason", reason);
        Count(Exclusions, decision.Disabled, "reason", "disabled");
        Count(Exclusions, decision.Draining, "reason", "draining");
        Count(Exclusions, decision.Saturated, "reason", "saturated");
        Count(Exclusions, decision.Cooling, "reason", "cooling");
        Count(Exclusions, decision.Unready, "reason", "unready");
        Count(Exclusions, decision.Filtered, "reason", "filtered");
        Count(Exclusions, decision.Excluded, "reason", "caller");
    }

    internal static void IncrementActive() => Interlocked.Increment(ref _activeLeaseCount);
    internal static void DecrementActive() => Interlocked.Decrement(ref _activeLeaseCount);

    internal static void LeaseReserved() => Count(LeaseEvents, 1, "event", "reserved");

    internal static void LeaseReleased(TimeSpan? elapsed) {
        Count(LeaseEvents, 1, "event", "released");
        try {
            if(elapsed is { } duration && LeaseDuration.Enabled)
                LeaseDuration.Record(Math.Max(0, duration.TotalSeconds));
        } catch(Exception) { }
    }

    internal static bool MeasuresLeaseDuration => LeaseDuration.Enabled;

    internal static void EndpointChanged(ILogger logger, EndpointTransition transition) {
        if(transition == EndpointTransition.None)
            return;
        if(logger == NullLogger.Instance && !Transitions.Enabled && Activity.Current?.Source != Source)
            return;
        string name = transition.ToString();
        Count(Transitions, 1, "transition", name);
        try {
            if(Activity.Current is { Source: var source } current && source == Source)
                current.AddEvent(new ActivityEvent("load_balancing.endpoint_transition",
                    tags: new ActivityTagsCollection { { "load_balancing.transition", name } }));
            if(logger == NullLogger.Instance)
                return;
            if(transition is EndpointTransition.LostReadiness or EndpointTransition.CooldownEntered)
                EndpointUnavailable(logger, name);
            else
                EndpointStateChanged(logger, name);
        } catch(Exception) { }
    }

    internal static bool ObserveCoalescingCallers(ILogger logger) => Coalescing.Enabled || logger != NullLogger.Instance;

    internal static void CoalescingEvent(ILogger logger, CoalescingTelemetryEvent outcome, Activity? work = null) {
        if(work is null && logger == NullLogger.Instance && !Coalescing.Enabled)
            return;
        string name = outcome.ToString();
        Count(Coalescing, 1, "event", name);
        try {
            work?.SetTag("load_balancing.outcome", name);
            if(logger != NullLogger.Instance)
                SharedWork(logger, name);
        } catch(Exception) { }
    }

    private static void Count(Counter<long> instrument, long count, string tag, string value) {
        try {
            if(count != 0 && instrument.Enabled)
                instrument.Add(count, new KeyValuePair<string, object?>(tag, value));
        } catch(Exception) { }
    }

    [LoggerMessage(2100, LogLevel.Debug, "Load-balancing selection returned {Reason} with {Eligible} eligible endpoints and {Excluded} endpoints excluded by the caller.")]
    private static partial void SelectionDecision(ILogger logger, string reason, int eligible, int excluded);

    [LoggerMessage(2101, LogLevel.Information, "Load-balancing endpoint state changed: {Transition}.")]
    private static partial void EndpointStateChanged(ILogger logger, string transition);

    [LoggerMessage(2102, LogLevel.Warning, "Load-balancing endpoint became unavailable: {Transition}.")]
    private static partial void EndpointUnavailable(ILogger logger, string transition);

    [LoggerMessage(2105, LogLevel.Error, "A built-in load-balancing policy selected an invalid candidate index.")]
    private static partial void SelectionInvariantFailed(ILogger logger);

    [LoggerMessage(2103, LogLevel.Debug, "Load-balancing shared work reported {Outcome}.")]
    private static partial void SharedWork(ILogger logger, string outcome);
}

internal enum EndpointTransition {
    None, ConfigurationUpdated, Enabled, Disabled, DrainStarted, ReadinessEstablished, LostReadiness,
    CooldownEntered, Recovered, WarmupStarted
}

internal enum CoalescingTelemetryEvent {
    OwnerStarted, Joined, CapacityReached, CallerCanceled, Succeeded, NoEligibleEndpoint, TimedOut, Stopped, Failed
}
