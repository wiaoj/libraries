using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Wiaoj.Resilience.Diagnostics;

/// <summary>
/// Central metrics provider for circuit breaker operations.
/// </summary>
internal static class ResilienceMetrics {
    public const string MeterName = "Wiaoj.Resilience";

    private static readonly string MeterVersion =
        typeof(ResilienceMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(ResilienceMetrics).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly Meter Meter = new(MeterName, MeterVersion);

    private static readonly Counter<long> DecisionCounter = Meter.CreateCounter<long>(
        name: "circuit_breaker.decisions",
        unit: "{decision}",
        description: "Number of circuit breaker execution decisions made.");

    private static readonly Counter<long> TripsCounter = Meter.CreateCounter<long>(
        name: "circuit_breaker.trips",
        unit: "{trip}",
        description: "Total number of times a circuit breaker tripped to the open state.");

    private static readonly Counter<long> SuccessCounter = Meter.CreateCounter<long>(
        name: "circuit_breaker.successes",
        unit: "{success}",
        description: "Total number of successful operations recorded.");

    private static readonly Counter<long> FailureCounter = Meter.CreateCounter<long>(
        name: "circuit_breaker.failures",
        unit: "{failure}",
        description: "Total number of failed operations recorded.");

    public static void RecordDecision(string strategy, CircuitState state, bool isAllowed) {
        if(!DecisionCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.strategy", strategy },
            { "resilience.circuit_state", state.ToString() },
            { "resilience.decision", isAllowed ? "allowed" : "denied" }
        };

        DecisionCounter.Add(1, tags);
    }

    public static void RecordTrip(string strategy, string reason) {
        if(!TripsCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.strategy", strategy },
            { "resilience.trip_reason", reason }
        };

        TripsCounter.Add(1, tags);
    }

    public static void RecordSuccess(string strategy, bool wasRecovered) {
        if(!SuccessCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.strategy", strategy },
            { "resilience.recovered", wasRecovered }
        };

        SuccessCounter.Add(1, tags);
    }

    public static void RecordFailure(string strategy) {
        if(!FailureCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.strategy", strategy }
        };

        FailureCounter.Add(1, tags);
    }
}