namespace Wiaoj.Polling.Npgsql;

/// <summary>Opt-in instrumentation for the PostgreSQL notification adapter.</summary>
public static class PostgresPollingTelemetry {
    /// <summary>The activity source for PostgreSQL listener setup and reconnection attempts.</summary>
    public const string ActivitySourceName = "Wiaoj.Polling.Npgsql";
}
