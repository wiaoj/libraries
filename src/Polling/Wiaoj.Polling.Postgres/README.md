# Wiaoj.Polling.Postgres

Register alongside AddPolling. Each instance uses one dedicated, unpooled
connection. Map each channel to one poller (payload ignored) or multiple
pollers (payload must exactly match one configured name).

    services.AddSingleton<IWakeSource>(sp => new PostgresWakeSource(connectionString,
        new Dictionary<string, string[]> { ["jobs"] = ["relay"] },
        sp.GetRequiredService<ILogger<PostgresWakeSource>>()));

Call SELECT pg_notify('jobs', '') in the transaction inserting work. Every
listener wakes its pollers on connection and reconnection. Notifications are
only hints: retain durable rows, periodic scans, claims and PollResult.NextAt.
