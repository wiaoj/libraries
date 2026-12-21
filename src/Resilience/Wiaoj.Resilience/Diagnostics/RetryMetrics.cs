using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Wiaoj.Resilience.Diagnostics;

internal static class RetryMetrics {
    public const string MeterName = "Wiaoj.Resilience.Retry";

    private static readonly string MeterVersion =
        typeof(RetryMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(RetryMetrics).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly Meter Meter = new(MeterName, MeterVersion);

    private static readonly Counter<long> AttemptsCounter = Meter.CreateCounter<long>(
        name: "retry.attempts",
        unit: "{attempt}",
        description: "Total number of retry attempts admitted after budget admission.");

    private static readonly Counter<long> RecoveriesCounter = Meter.CreateCounter<long>(
        name: "retry.recoveries",
        unit: "{recovery}",
        description: "Total number of operations that succeeded after one or more retries.");

    private static readonly Counter<long> ExhaustedCounter = Meter.CreateCounter<long>(
        name: "retry.exhausted",
        unit: "{failure}",
        description: "Total number of operations that failed without recovering.");

    public static void RecordAttempt(int attemptNumber) {
        if(!AttemptsCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.attempt", attemptNumber }
        };

        AttemptsCounter.Add(1, tags);
    }

    public static void RecordRecovered(int attempts) {
        if(!RecoveriesCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.retry_attempts", attempts }
        };

        RecoveriesCounter.Add(1, tags);
    }

    public static void RecordExhausted(int attempts) {
        if(!ExhaustedCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.retry_attempts", attempts }
        };

        ExhaustedCounter.Add(1, tags);
    }
}