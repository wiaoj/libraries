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
