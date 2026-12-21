using System.Reflection;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wiaoj.LoadBalancing.Http;

internal static partial class LoadBalancedHttpTelemetry {
    private const string Name = "Wiaoj.LoadBalancing.Http";
    private static readonly string Version =
        typeof(LoadBalancedHttpTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(LoadBalancedHttpTelemetry).Assembly.GetName().Version?.ToString() ?? "1.0.0";
    private static readonly Meter Meter = new(Name, Version);
    private static readonly Counter<long> Attempts = Meter.CreateCounter<long>("wiaoj.load_balancing.http.attempts", "{attempt}");

    internal static ILogger Logger(ILoggerFactory factory) {
        try {
            return factory.CreateLogger(Name);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            return NullLogger.Instance;
        }
    }

    internal static void Report(ILogger logger, HttpTelemetryOutcome outcome) {
        if(logger == NullLogger.Instance && !Attempts.Enabled)
            return;

        string name = outcome.ToString();
        try {
            if(Attempts.Enabled)
                Attempts.Add(1, new KeyValuePair<string, object?>("outcome", name));
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
        try {
            if(logger != NullLogger.Instance)
                HttpAttempt(logger, name);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) { }
    }

    [LoggerMessage(2104, LogLevel.Debug, "Load-balancing HTTP attempt reported {Outcome}.")]
    private static partial void HttpAttempt(ILogger logger, string outcome);
}

internal enum HttpTelemetryOutcome {
    Responded, RateLimited, BackendFailure, UnobservedResponse, Canceled, PolicyDenied,
    AdmissionDenied, DeadlineExceeded, LocalFailure
}
