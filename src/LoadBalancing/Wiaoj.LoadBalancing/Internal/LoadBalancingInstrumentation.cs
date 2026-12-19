using System.Reflection;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wiaoj.LoadBalancing.Internal;

internal static partial class LoadBalancingInstrumentation {
    // Instrumentation must never change an operation's outcome; fatal runtime exceptions still propagate.
    internal const string Name = "Wiaoj.LoadBalancing";
    private static readonly string Version =
        typeof(LoadBalancingInstrumentation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(LoadBalancingInstrumentation).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    private static readonly ActivitySource Source = new(Name, Version);
    private static readonly Meter Meter = new(Name, Version);
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>("wiaoj.load_balancing.selection.attempts", "{attempt}");
    private static readonly Counter<long> Exclusions = Meter.CreateCounter<long>("wiaoj.load_balancing.selection.exclusions", "{endpoint}");
    private static long _activeLeaseCount;
    private static readonly ObservableGauge<long> Active = Meter.CreateObservableGauge<long>(
        "wiaoj.load_balancing.leases.active", static () => Volatile.Read(ref _activeLeaseCount), "{lease}");
    private static readonly Counter<long> LeaseEvents = Meter.CreateCounter<long>("wiaoj.load_balancing.leases.events", "{lease}");
    private static readonly Histogram<double> LeaseDuration = Meter.CreateHistogram<double>("wiaoj.load_balancing.leases.duration", "s");
    private static readonly Counter<long> Transitions = Meter.CreateCounter<long>("wiaoj.load_balancing.endpoint.transitions", "{transition}");
    private static readonly Counter<long> Coalescing = Meter.CreateCounter<long>("wiaoj.load_balancing.coalescing.events", "{event}");
    private static readonly Counter<long> CapacityCleanupFailures = Meter.CreateCounter<long>(
        "wiaoj.load_balancing.capacity.cleanup_failures", "{failure}");
    private static readonly Counter<long> ExecutionFaults = Meter.CreateCounter<long>(
        "wiaoj.load_balancing.execution.faults", "{failure}");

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
    internal static Activity? StartQuota() => Start("load_balancing.quota.acquire");

    private static Activity? Start(string operation) {
        Activity? parent = Activity.Current;
        try {
            return Source.StartActivity(operation, ActivityKind.Internal);
        } catch(Exception) {
            // ActivityStarted can throw after the new activity became ambient.
            // Only dispose the failed span we own, never a listener's foreign activity.
            Activity? failed = Activity.Current;
            if(!ReferenceEquals(failed, parent) && failed?.Source == Source && failed.OperationName == operation)
                Stop(failed);
            RestoreAmbient(parent);
            return null;
        }
    }

    internal static void Stop(Activity? activity) {
        Activity? before = Activity.Current;
        Activity? restore = ReferenceEquals(before, activity) ? activity?.Parent : before;
        try {
            activity?.Dispose();
        } catch(Exception) {
            // ActivityStopped can throw before Activity.Stop restores its previous ambient scope.
            RestoreAmbient(restore);
        }
    }

    private static void RestoreAmbient(Activity? activity) {
        try { Activity.Current = activity; }
        catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    internal static void ReportSelection(ILogger logger, Activity? activity, in LoadBalancingDecision decision, bool internalInvariantFailure) {
        if(activity is not { IsAllDataRequested: true } && logger == NullLogger.Instance && !Attempts.Enabled && !Exclusions.Enabled)
            return;
        string reason = decision.Reason.ToString();
        try {
            if(activity is { IsAllDataRequested: true }) {
                activity.SetTag("load_balancing.outcome", reason);
                activity.SetTag("load_balancing.eligible", decision.Eligible);
                activity.SetTag("load_balancing.excluded", decision.Excluded);
                activity.SetTag("load_balancing.disabled", decision.Disabled);
                activity.SetTag("load_balancing.draining", decision.Draining);
                activity.SetTag("load_balancing.saturated", decision.Saturated);
                activity.SetTag("load_balancing.cooling", decision.Cooling);
                activity.SetTag("load_balancing.unready", decision.Unready);
                activity.SetTag("load_balancing.filtered", decision.Filtered);
            }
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

    internal static void SelectionFailed(ILogger logger, Activity? activity, string phase) {
        try {
            if(activity is { IsAllDataRequested: true }) {
                activity.SetTag("load_balancing.outcome", "Faulted");
                activity.SetTag("load_balancing.failure_phase", phase);
                activity.SetStatus(ActivityStatusCode.Error);
            }
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
        try {
            if(logger != NullLogger.Instance)
                SelectionFault(logger, phase);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
        Count(Attempts, 1, "reason", "Faulted");
    }

    internal static void WorkPhase(Activity? activity, string phase) {
        try {
            if(activity is { IsAllDataRequested: true })
                activity.SetTag("load_balancing.failure_phase", phase);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    internal static void ReportQuota(ILogger logger, Activity? activity, string outcome,
        int selectionAttempts, int quotaDenials, TimeSpan? retryAfter) {
        try {
            if(activity is { IsAllDataRequested: true }) {
                activity.SetTag("load_balancing.outcome", outcome);
                activity.SetTag("load_balancing.selection_attempts", selectionAttempts);
                activity.SetTag("load_balancing.quota_denials", quotaDenials);
                activity.SetTag("load_balancing.has_retry_after", retryAfter.HasValue);
                if(retryAfter is { } retry)
                    activity.SetTag("load_balancing.retry_after_seconds", retry.TotalSeconds);
                if(outcome == "Faulted")
                    activity.SetStatus(ActivityStatusCode.Error);
            }
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
        try {
            if(logger != NullLogger.Instance)
                QuotaDecision(logger, outcome, selectionAttempts, quotaDenials, retryAfter.HasValue);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    internal static void IncrementActive() => Interlocked.Increment(ref _activeLeaseCount);
    internal static void DecrementActive() => Interlocked.Decrement(ref _activeLeaseCount);

    internal static void LeaseReserved() => Count(LeaseEvents, 1, "event", "reserved");

    internal static void LeaseReleased(TimeSpan? elapsed) {
        Count(LeaseEvents, 1, "event", "released");
        try {
            if(elapsed is { } duration && LeaseDuration.Enabled)
                LeaseDuration.Record(Math.Max(0, duration.TotalSeconds));
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    internal static bool MeasuresLeaseDuration => LeaseDuration.Enabled;

    internal static void ExecutionFault(ExecutionFaultPhase phase) {
        if(ExecutionFaults.Enabled)
            Count(ExecutionFaults, 1, "phase", phase.ToString());
    }

    internal static void UntransferredCapacityReleaseFailed(ILogger logger) {
        Count(CapacityCleanupFailures, 1, "phase", "untransferred");
        try {
            if(logger != NullLogger.Instance)
                UntransferredCapacityReleaseWarning(logger);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    internal static void EndpointChanged(ILogger logger, EndpointTransition transition) {
        if(transition == EndpointTransition.None)
            return;
        Activity? transitionActivity = Activity.Current;
        bool trace = transitionActivity is { IsAllDataRequested: true, Source: var source } && source == Source;
        if(logger == NullLogger.Instance && !Transitions.Enabled && !trace)
            return;
        string name = transition.ToString();
        Count(Transitions, 1, "transition", name);
        try {
            if(trace)
                transitionActivity!.AddEvent(new ActivityEvent("load_balancing.endpoint_transition",
                    tags: new ActivityTagsCollection { { "load_balancing.transition", name } }));
            if(logger == NullLogger.Instance)
                return;
            if(transition is EndpointTransition.LostReadiness or EndpointTransition.CooldownEntered)
                EndpointUnavailable(logger, name);
            else
                EndpointStateChanged(logger, name);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    internal static bool ObserveCoalescingCallers(ILogger logger) => Coalescing.Enabled || logger != NullLogger.Instance;

    internal static void CoalescingEvent(ILogger logger, CoalescingTelemetryEvent outcome, Activity? work = null,
        string? cancellationReason = null) {
        if(work is not { IsAllDataRequested: true } && logger == NullLogger.Instance && !Coalescing.Enabled)
            return;
        string name = outcome.ToString();
        Count(Coalescing, 1, "event", name);
        try {
            if(work is { IsAllDataRequested: true }) {
                work.SetTag("load_balancing.outcome", name);
                if(outcome is CoalescingTelemetryEvent.Succeeded or CoalescingTelemetryEvent.NoEligibleEndpoint)
                    work.SetTag("load_balancing.failure_phase", null);
                if(cancellationReason is not null)
                    work.SetTag("load_balancing.cancellation_reason", cancellationReason);
                if(outcome == CoalescingTelemetryEvent.Failed)
                    work.SetStatus(ActivityStatusCode.Error);
            }
            if(logger != NullLogger.Instance)
                SharedWork(logger, name);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    private static void Count(Counter<long> instrument, long count, string tag, string value) {
        try {
            if(count != 0 && instrument.Enabled)
                instrument.Add(count, new KeyValuePair<string, object?>(tag, value));
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    [LoggerMessage(2100, LogLevel.Debug, "Load-balancing selection returned {Reason} with {Eligible} eligible endpoints and {Excluded} endpoints excluded by the caller.")]
    private static partial void SelectionDecision(ILogger logger, string reason, int eligible, int excluded);

    [LoggerMessage(2101, LogLevel.Information, "Load-balancing endpoint state changed: {Transition}.")]
    private static partial void EndpointStateChanged(ILogger logger, string transition);

    [LoggerMessage(2102, LogLevel.Warning, "Load-balancing endpoint became unavailable: {Transition}.")]
    private static partial void EndpointUnavailable(ILogger logger, string transition);

    [LoggerMessage(2105, LogLevel.Error, "A built-in load-balancing policy selected an invalid candidate index.")]
    private static partial void SelectionInvariantFailed(ILogger logger);

    [LoggerMessage(2106, LogLevel.Debug, "Load-balancing selection faulted during {Phase}.")]
    private static partial void SelectionFault(ILogger logger, string phase);

    [LoggerMessage(2107, LogLevel.Debug, "Load-balancing quota returned {Outcome} after {SelectionAttempts} selections and {QuotaDenials} quota denials; retry advice available: {HasRetryAfter}.")]
    private static partial void QuotaDecision(ILogger logger, string outcome, int selectionAttempts, int quotaDenials, bool hasRetryAfter);

    [LoggerMessage(2108, LogLevel.Warning, "An untransferred external capacity reservation failed to release. Remote capacity reclamation is unconfirmed.")]
    private static partial void UntransferredCapacityReleaseWarning(ILogger logger);

    [LoggerMessage(2103, LogLevel.Debug, "Load-balancing shared work reported {Outcome}.")]
    private static partial void SharedWork(ILogger logger, string outcome);
}

internal enum EndpointTransition {
    None, ConfigurationUpdated, Enabled, Disabled, DrainStarted, ReadinessEstablished, LostReadiness,
    CooldownEntered, Recovered, WarmupStarted
}

internal enum CoalescingTelemetryEvent {
    OwnerStarted, Joined, CapacityReached, CallerCanceled, Succeeded, NoEligibleEndpoint, TimedOut, Stopped, Failed, OperationCanceled
}

internal enum ExecutionFaultPhase {
    Observation, RejectedOrFailedRelease, DetachedOwner, CancellationCallbacks, AbandonedResultCleanup
}
