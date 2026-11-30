using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Wiaoj.Resilience.Http.Diagnostics;

internal static class HttpResilienceMetrics {
    public const string MeterName = "Wiaoj.Resilience.Http";

    private static readonly string MeterVersion =
        typeof(HttpResilienceMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(HttpResilienceMetrics).Assembly.GetName().Version?.ToString()
        ?? "1.0.0";

    public static readonly Meter Meter = new(MeterName, MeterVersion);

    private static readonly Counter<long> RetryAttemptsCounter = Meter.CreateCounter<long>(
        name: "http.resilience.retry.attempts",
        unit: "{attempt}",
        description: "Total number of HTTP retry attempts scheduled.");

    private static readonly Counter<long> RetryRecoveriesCounter = Meter.CreateCounter<long>(
        name: "http.resilience.retry.recoveries",
        unit: "{recovery}",
        description: "Total number of HTTP requests that succeeded after one or more retries.");

    private static readonly Counter<long> RetryExhaustedCounter = Meter.CreateCounter<long>(
        name: "http.resilience.retry.exhausted",
        unit: "{failure}",
        description: "Total number of HTTP requests that exhausted all configured retry attempts.");

    public static void RecordAttempt(string pipelineName, string key, int attemptNumber) {
        if(!RetryAttemptsCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.pipeline", pipelineName },
            { "resilience.key", key },
            { "resilience.attempt", attemptNumber }
        };

        RetryAttemptsCounter.Add(1, tags);
    }

    public static void RecordRecovered(string pipelineName, string key, int attempts) {
        if(!RetryRecoveriesCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.pipeline", pipelineName },
            { "resilience.key", key },
            { "resilience.retry_attempts", attempts }
        };

        RetryRecoveriesCounter.Add(1, tags);
    }

    public static void RecordExhausted(string pipelineName, string key, int attempts) {
        if(!RetryExhaustedCounter.Enabled) {
            return;
        }

        TagList tags = new() {
            { "resilience.pipeline", pipelineName },
            { "resilience.key", key },
            { "resilience.retry_attempts", attempts }
        };

        RetryExhaustedCounter.Add(1, tags);
    }
}