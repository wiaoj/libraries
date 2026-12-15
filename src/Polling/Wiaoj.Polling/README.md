# Wiaoj.Polling

Adaptive background polling and look-ahead scheduled item dispatching for .NET, with optional distributed leader election, wake sources, health checks, and OpenTelemetry instrumentation.

Public contracts, options, and control interfaces live in [`Wiaoj.Polling.Abstractions`](../Wiaoj.Polling.Abstractions/README.md).

## Installation

This package targets .NET 11. During the pilot, use a local package feed or a
project reference. The production publishing solution does not include it.

Reference `Wiaoj.Polling.Abstractions` in your Application or Domain projects if you want to implement `IPoller` or `IItemPoller<T>` without pulling in hosting dependencies.

---

## Choosing a Polling Mode

`Wiaoj.Polling` provides two execution models built on top of the same scheduling, leader-election, backoff, health-check, and telemetry engine:

| Mode | Registration | Best For |
|---|---|---|
| **Poller Mode** | `AddPoller<TPoller>` / `AddPoller(...)` | Batch or cursor polling (outbox publishing, queue draining, API sync, periodic sweeps) where work is pulled and processed in custom ticks. |
| **Item Mode** | `AddItemPoller<T, TPoller>` / `AddItemPoller<T>(...)` | Future-dated records with per-item `DueAt` timestamps (reminders, delayed webhooks, retry schedules, cron triggers). Prefetches a look-ahead window into an in-memory min-heap and dispatches each item when due. |

---

## Poller Mode (`IPoller`)

Implement `IPoller` (registered as a **singleton**; each tick receives a fresh **scoped** `IServiceProvider`) or pass a delegate directly:

```csharp
public sealed class OutboxPoller : IPoller, IPollerLifecycle {
    public Task OnBecameLeaderAsync(IServiceProvider services, CancellationToken ct) {
        // Optional startup/leadership initialization using a scoped provider.
        return Task.CompletedTask;
    }

    public async ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct) {
        var db = services.GetRequiredService<AppDbContext>();
        int processed = await PublishPendingBatchAsync(db, ct);

        if(processed == 100) return PollResult.Busy;   // Immediately run again
        if(processed > 0)    return PollResult.Active; // Wait ActiveInterval
        return PollResult.Idle;                        // Exponential backoff up to MaxSleep
    }

    public Task OnLostLeaderAsync(CancellationToken ct) {
        // Optional cleanup when leadership ends or on shutdown.
        return Task.CompletedTask;
    }
}
```

Register in DI:

```csharp
services.AddPolling(p => {
    p.AddPoller<OutboxPoller>("outbox", o => {
        o.Leader("poller:outbox", ttl: TimeSpan.FromSeconds(15));
        o.ActiveInterval = TimeSpan.FromSeconds(2);
        o.IdleMin = TimeSpan.FromSeconds(1);
        o.MaxSleep = TimeSpan.FromSeconds(30);
        o.CancelActiveTickOnShutdown = false;
        o.ShutdownGracePeriod = TimeSpan.FromSeconds(10);
    });

    // Delegate-based poller (also receives a fresh scoped IServiceProvider per tick)
    p.AddPoller("heartbeat", async (sp, ct) => {
        await sp.GetRequiredService<IHeartbeatService>().BeatAsync(ct);
        return PollResult.NextAt(DateTimeOffset.UtcNow.AddMinutes(1));
    });
});
```

### `PollResult` Kinds

* `PollResult.Busy` — Work was performed; schedules the next tick immediately.
* `PollResult.Active` — Ongoing work; waits `ActiveInterval` (with jitter).
* `PollResult.Idle` — Nothing to do; applies exponential backoff starting at `IdleMin` up to `MaxSleep`.
* `PollResult.NextAt(at)` — Sleeps until `at` (clamped to `MaxSleep`).

---

## Item Mode (`IItemPoller<T>`)

Implement `IItemPoller<T>` (registered as **scoped**, so it can inject `DbContext` directly). Optionally implement `IClaimsItems<T>`, `IReschedulesItems<T>`, and `IHasNextDue`:

```csharp
public sealed class ReminderPoller(AppDbContext db)
    : IItemPoller<Reminder>, IClaimsItems<Reminder>, IReschedulesItems<Reminder>, IHasNextDue {

    public static DateTimeOffset DueAt(Reminder item) => item.FireAt;
    public static object KeyOf(Reminder item) => item.Id;

    public Task<DateTimeOffset?> NextDueAsync(CancellationToken ct) =>
        db.Reminders
          .Where(x => !x.Completed)
          .MinAsync(x => (DateTimeOffset?)x.FireAt, ct);

    public Task<List<Reminder>> FetchAsync(DateTimeOffset until, int limit, CancellationToken ct) =>
        db.Reminders
          .AsNoTracking()
          .Where(x => !x.Completed && x.FireAt <= until)
          .OrderBy(x => x.FireAt)
          .Take(limit)
          .ToListAsync(ct);

    public async Task<bool> ClaimAsync(Reminder item, CancellationToken ct) {
        int rows = await db.Reminders
            .Where(x => x.Id == item.Id && !x.Completed && x.Version == item.Version)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, x => x.Version + 1), ct);
        return rows == 1;
    }

    public async Task HandleAsync(Reminder item, CancellationToken ct) {
        await SendReminderAsync(item, ct);
    }

    public async Task<Reminder?> RescheduleAsync(Reminder item, CancellationToken ct) {
        // Persist the next occurrence first. Returning it only hints to the in-memory buffer.
        return await PersistNextOccurrenceAsync(item, ct);
    }
}
```

Register in DI:

```csharp
services.AddPolling(p => {
    p.AddItemPoller<Reminder, ReminderPoller>("reminders", o => {
        o.Leader("poller:reminders");
        o.RefreshEvery = TimeSpan.FromMinutes(1);
        o.LookAhead = TimeSpan.FromSeconds(90);
        o.MaxIdleCheck = TimeSpan.FromSeconds(30);
        o.MaxBatch = 500;
        o.MaxConcurrency = 4;
    });
});
```

Set `Capacity` to opt into combined admission control. The scheduler reserves
`min(MaxBatch, Capacity - pending - active)` rows before invoking Fetch. Apply that
limit in the read-only source query, ordered by due time with a stable key tie-break;
never advance a cursor over rejected rows. A full page (including duplicates)
does not prove absence. Overlapping keys use their existing slots; claim only at
dispatch and durably retire successful items before returning. A blocked key can
occupy a short page until it is claimed or completed; exclude leased records
in the query. Full queues keep admitted rows, including future work: choose a
short look-ahead and invalidate changed rows explicitly. Saturation defers reads
until completion, wake or the refresh timer. Inspect `GetStatus(name).Admission`
for reserved slots, pending/active, limit, deferred polls, oldest pending age and heap.
This limits item count, not bytes: use lightweight bounded projections and fetch
large bodies only after claim. No exactly-once or payload sizing guarantee is implied.

> **Default (Capacity unset):** `MaxBatch` bounds both a fetch response and the live look-ahead queue, excluding in-flight handlers (bounded by `MaxConcurrency`). An oversized response is rejected before any returned row is buffered. At capacity, earlier items are kept; backing-store reads must continue to expose deferred rows. Treat `RescheduleAsync` as a hint only after the new occurrence has been persisted.
>
> Use an atomic, ownership-checked claim before side effects. The heap and recent-completion cache are in memory and cannot guarantee exactly-once processing across workers, lease loss, or restart.

---

The example is illustrative: incrementing a record version alone does not acquire a durable claim or make dispatch exactly-once. Keep atomic claim and completion semantics in the application store when multiple workers or restarts matter.

## Runtime Control & Wake Sources

`IPollingControl` and `IItemPollingControl` allow runtime inspection and control:

`PollerStatus.Items` is null for tick pollers. Item pollers report logical
`PendingCount` and `InflightCount` together, including zero counts when empty
and when no combined capacity limit is configured. The optional `Admission`
snapshot adds bounded-capacity diagnostics, including physical `HeapEntries`,
which can exceed the logical pending count due to stale heap entries.

* `Wake(name)` / `WakeAt(name, at)` — Wakes a sleeping poller immediately or no later than `at`.
* `Pause(name)` / `Resume(name)` — Allows active ticks/items to finish, prevents subsequent ticks until resumed, and keeps leadership renewal running while paused.
* `GetStatus(name)` / `GetStatuses()` — Exposes state, leadership, pause flag, tick timestamps, next wake time, consecutive errors, and item heap/inflight counts.
* `IItemPollingControl.Invalidate(name, key, refresh)` — Evicts a deleted or modified item from memory (using the exact same CLR key type returned by `KeyOf`) and optionally triggers an immediate store refresh.

Implement `IWakeSource` and register it with `AddWakeSource<TSource>()` to translate external notifications (e.g., message bus events or PostgreSQL `LISTEN/NOTIFY`) into `Wake` / `WakeAt` calls:

```csharp
services.AddPolling(p => {
    p.AddWakeSource<PostgresNotifyWakeSource>();
    p.AddItemPoller<Reminder, ReminderPoller>("reminders");
});
```

---

## Leader Election

By default, `Wiaoj.Polling` uses an in-process `ILeaderElector` suitable only for single-instance deployments. For multi-instance deployments, register a distributed `ILeaderElector` with `UseLeaderElector<TElector>()`:

```csharp
services.AddPolling(p => {
    p.UseLeaderElector<RedisLeaderElector>();
    p.AddPoller<OutboxPoller>("outbox", o => o.Leader("poller:outbox", TimeSpan.FromSeconds(15)));
});
```

* The engine attempts renewal around `LeaderTtl / 3`. It budgets renewal using the monotonic timestamp and cancels local leadership work at its safety deadline (80% of the confirmed lease TTL), even if a returned renewal task is still pending. For a custom provider, renewal and release must be bound to the original lease, including if they race.
* A timer or cancellation request cannot forcibly stop user code. Callbacks must return their asynchronous operation promptly and obey cancellation. A noncooperative callback can continue after local lock loss or shutdown; use durable ownership checks and idempotent effects.
* Adapters can expose `ILeaderLease.LockLostToken` to cancel active work immediately upon lock loss rather than waiting for the next renewal cycle.
* For critical item workloads, implement `IClaimsItems<T>` (conditional `UPDATE`) as a defense-in-depth guard during leadership transitions.

---

## Graceful Shutdown

* **Poller mode:** Active ticks receive immediate cancellation by default (`CancelActiveTickOnShutdown = true`). Setting `CancelActiveTickOnShutdown = false` lets the active tick finish within `ShutdownGracePeriod` while keeping leadership alive until drained (leadership loss still cancels immediately).
* **Host:** The engine stops waiting at the host shutdown deadline; it does not forcibly terminate user callbacks.
* **Item mode:** In-flight handlers are allowed up to `ShutdownGracePeriod` to finish before cancellation (while holding leadership). Setting `ShutdownGracePeriod = TimeSpan.Zero` cancels immediately; `Timeout.InfiniteTimeSpan` waits until completion or the host shutdown deadline.

Handlers must observe their `CancellationToken` to unwind cleanly.

---

## Health Checks

Health checks are opt-in via `Microsoft.Extensions.Diagnostics.HealthChecks`:

```csharp
services.AddHealthChecks().AddPolling(configure: o => {
    o.DegradedErrorThreshold = 1;
    o.UnhealthyErrorThreshold = 3;
    o.StallTolerance = TimeSpan.FromSeconds(30);
});
```

* A faulted runner or `ConsecutiveErrors >= UnhealthyErrorThreshold` reports **Unhealthy**.
* `ConsecutiveErrors >= DegradedErrorThreshold` reports **Degraded**.
* An unpaused leader sleeping past `NextWakeAt + StallTolerance` reports **Degraded** (followers and paused pollers are not considered stalled).

---

## OpenTelemetry

Subscribe to `PollingTelemetry.MeterName` and `PollingTelemetry.ActivitySourceName` in your OpenTelemetry setup:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter(PollingTelemetry.MeterName))
    .WithTracing(t => t.AddSource(PollingTelemetry.ActivitySourceName));
```

### Emitted Metrics

| Metric | Type | Tags |
|---|---|---|
| `wiaoj.polling.ticks` | Counter (`{tick}`) | `polling.name`, `result` |
| `wiaoj.polling.tick.duration` | Histogram (`ms`) | `polling.name`, `result` |
| `wiaoj.polling.items.dispatched` | Counter (`{item}`) | `polling.name` |
| `wiaoj.polling.items.claim_skipped` | Counter (`{item}`) | `polling.name` |
| `wiaoj.polling.items.failed` | Counter (`{item}`) | `polling.name` |
| `wiaoj.polling.leader` | ObservableGauge | `polling.name` |
| `wiaoj.polling.heap.count` | ObservableGauge (`{item}`) | `polling.name` |
| `wiaoj.polling.inflight.count` | ObservableGauge (`{item}`) | `polling.name` |

### Emitted Activities

* `Wiaoj.Polling.Tick` — tags: `polling.name`, `polling.result`
* `Wiaoj.Polling.Item` — tags: `polling.name`, `polling.item.key`
