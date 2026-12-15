# Wiaoj.Polling.Npgsql

Register alongside AddPolling. Each instance uses one dedicated, unpooled
connection. Map each channel to one poller (payload ignored) or multiple
pollers (payload must exactly match one configured name).

    using Microsoft.Extensions.DependencyInjection;
    using Wiaoj.Polling;

    services.AddPolling(p => p.AddNpgsqlWakeSource(connectionString,
        new Dictionary<string, string[]> { ["jobs"] = ["relay"] }));

The polling host starts and stops each listener. Every call adds a separate
listener, even for the same database and channels; call once per desired
connection/channel set. Calls targeting different databases coexist. Route
names are copied at registration, so subsequent caller mutations have no
effect. The integration suite exercises PostgreSQL 18.6.

Call SELECT pg_notify('jobs', '') in the transaction inserting work. Every
listener wakes its pollers on connection and reconnection. Notifications are
only hints: retain durable rows, periodic scans, claims and PollResult.NextAt.

## Tracing

If you collect traces, subscribe to `PostgresPollingTelemetry.ActivitySourceName` (for example,
`tracing.AddSource(PostgresPollingTelemetry.ActivitySourceName)`). This is independent of the
core `PollingTelemetry.ActivitySourceName`: it traces each PostgreSQL listener setup attempt
(connect and LISTEN), including reconnects, not the idle wait or individual notifications.
The span reports whether it is a reconnect and the setup outcome, plus a bounded error
category for failures. Cancellation during shutdown is not reported as an error.
The adapter does not tag the database host, channel, route, payload or credentials.

If you separately collect Npgsql driver traces, its database spans can also appear under
this internal setup span. Choose which sources you want to collect; the Polling adapter
does not configure or require an exporter.
