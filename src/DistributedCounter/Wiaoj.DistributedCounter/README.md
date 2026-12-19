# Wiaoj.DistributedCounter

The core runtime engine, in-memory storage provider, background synchronization service, and dependency injection integration for the `Wiaoj.DistributedCounter` library.

---

## Installation

```bash
dotnet add package Wiaoj.DistributedCounter
```

---

## What This Package Contains

- **`DistributedCounterFactory`:** Resolves and caches counter instances (`IDistributedCounter`) by name or marker tag (`TTag`), applying configured synchronization strategies and dedicated storage backends.
- **`TypedDistributedCounterWrapper<TTag>`:** Generic wrapper registered in DI as `IDistributedCounter<TTag>`, delegating operations to factory-resolved counters and supporting sub-key scoping (`.ForKey(key)`).
- **`InMemoryCounterStorage`:** Thread-safe `ICounterStorage` implementation using `ConcurrentDictionary`, `TimeProvider`-based sliding expiration, and CAS (Compare-And-Swap) loops for quota checks.
- **`CounterAutoFlushService`:** An `IHostedService` background worker that periodically collects pending in-memory deltas from buffered counters and executes batch writes against their respective storage providers.
- **`DistributedCounterService`:** Service for batch counter queries (`GetValuesAsync`), manual flush triggers (`FlushAllAsync`), and system-wide resets (`ResetAllAsync`).
- **Object Pool Integration:** Reuses internal `Dictionary<string, CounterValue>` buffers via `Wiaoj.ObjectPool` to reduce heap allocations on batch retrieval paths.

---

## Dependency Injection Setup

### Basic Registration (In-Memory)

```csharp
using Wiaoj.DistributedCounter;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDistributedCounter(counter => {
    // Set in-memory storage as default backend
    counter.UseInMemory();

    // Enable background periodic auto-flush for buffered counters
    counter.AddAutoFlush();

    // Register an immediate counter (direct storage writes)
    counter.AddImmediateCounter<RateLimitTag>();

    // Register a buffered counter (in-memory aggregation with periodic flush)
    counter.AddBufferedCounter<PageViewsTag>();
});
```

---

### Configuration Options

```csharp
builder.Services.AddDistributedCounter(counter => {
    counter.Configure(options => {
        options.GlobalKeyPrefix = "app:counters:";
        options.DefaultStrategy = CounterStrategy.Buffered;
        options.AutoFlushInterval = TimeSpan.FromSeconds(5);
    });

    counter.UseInMemory();
    counter.AddAutoFlush();

    // Per-tag strategy and storage overrides
    counter.AddCounter<SecurityTag>(cfg => {
        cfg.Strategy = CounterStrategy.Immediate;
        cfg.UseInMemory();
    });
});
```

---

## Synchronization Strategies

### 1. `Immediate` (`ImmediateDistributedCounter`)
- Every call to `IncrementAsync`, `DecrementAsync`, `TryIncrementAsync`, `TryDecrementAsync`, `SetAsync`, or `ResetAsync` executes directly against the configured `ICounterStorage`.
- Recommended for rate limiting, quotas, and scenarios requiring absolute cross-instance consistency.

### 2. `Buffered` (`BufferedDistributedCounter`)
- Calls to `IncrementAsync` and `DecrementAsync` update a local delta in memory using atomic operations (`Interlocked`).
- Calls to `GetValueAsync` return the cached base value plus local pending deltas.
- Calls to `TryIncrementAsync` or `TryDecrementAsync` first force a local flush to storage, then evaluate the limit remotely.
- Pending deltas are collected and committed in batches by `CounterAutoFlushService`.
- If an external process changes the remote value, the counter detects the drift during flush response synchronization and adjusts its local base value (self-healing).
- Confirmed unapplied updates remain buffered; unknown post-dispatch outcomes are not automatically retried.

---

## In-Memory Storage (`InMemoryCounterStorage`)

`InMemoryCounterStorage` provides a standalone storage backend without external dependencies:

- **Sliding Expiration:** Tracks expiration timestamps per key relative to the injected `TimeProvider`.
- **Atomic Quota Checks:** Implements `TryIncrementAsync` and `TryDecrementAsync` via lock-free update loops on `ConcurrentDictionary`.
- **Batch Operations:** Implements `BatchIncrementAsync` and `GetManyAsync` for multi-key updates and queries.

```csharp
// Standalone usage outside Microsoft DI
TimeProvider timeProvider = TimeProvider.System;
ICounterStorage storage = new InMemoryCounterStorage(timeProvider);

CounterKey key = new("test:key");
await storage.AtomicIncrementAsync(key, 1, CounterExpiry.FromMinutes(1), CancellationToken.None);
```

---

## Background Worker (`CounterAutoFlushService`)

When enabled via `.AddAutoFlush()`, `CounterAutoFlushService`:

1. Runs on a `PeriodicTimer` driven by `options.AutoFlushInterval` and `TimeProvider`.
2. Gathers all active `BufferedDistributedCounter` instances from `IBufferedCounterSource`.
3. Groups counters by their assigned `ICounterStorage` reference.
4. Rents array buffers from `ArrayPool<T>` and flushes each storage group, using per-item outcomes when supported.
5. Settles each captured update before reporting results, retries only confirmed unapplied work, and synchronizes confirmed remote values.
6. Stops admitting periodic flushes at shutdown. If existing periodic work has ended and the host's shutdown token is still active, the worker attempts one final flush. The first stop call owns the attempt and its deadline, even if its token is already canceled. Repeated stop calls do not start another flush.

The final flush is best effort, not a durability guarantee. If the host's shutdown deadline is already expired, no final storage call is made. If a provider ignores cancellation, the host stops waiting at its deadline without starting an overlapping flush. An already dispatched operation can still settle later; an unconfirmed outcome is not automatically retried.

---

### Storage integer boundaries

Storage values, deltas and limits are signed 64-bit integers. An unconditional storage increment
by a positive or negative delta that would overflow fails without changing the value or TTL.
Limit-checked operations reject unrepresentable results without touching the key or TTL;
reported capacity saturates at `long.MaxValue`. Compare-and-exchange uses the exact stored
integer, not a rounded numeric approximation.

The legacy `BatchIncrementAsync` method is not a transaction: the in-memory and test stores
stop at the first failed update, while Redis pipelines the independent updates and later items
can still commit. A rejected numeric overflow leaves that item's value and TTL unchanged.
Do not use the legacy result buffer after a batch fails or blindly retry the whole batch.
Existing expiration policies on successful
unconditional increments are unchanged.

### Partial buffered flushes

A flush is not a transaction across counters. A confirmed update advances the
local base and is not replayed. A confirmed unapplied update stays pending with
its captured expiration; a newer buffered finite expiration takes precedence.
Cancellation before dispatch does not discard pending updates. Flushes and
storage mutations are serialized for each buffered counter instance, while later
increments can accumulate during a pending flush.

Storage providers can implement `ICounterBatchOutcomeStorage` to confirm
individual updates even when a batch throws. For providers using only
`ICounterStorage`, a failed batch gives no reliable per-item outcome. Redis
successful replies are confirmed individually; an error or lost reply after
dispatch is not assumed to mean that the command made no change. Direct
flushes also use reported per-item outcomes when available, so confirmed
non-application leaves the delta and its expiry pending. A threshold or
compare-and-exchange operation does not proceed after an unconfirmed flush.
Once dispatched, the threshold or compare-and-exchange mutation is not a
buffered update and is not automatically replayed by this policy.
A failed explicit set or reset after dispatch is also ambiguous: the captured
delta and expiry are withheld until the counter is reconciled.
An unknown buffered update is retained in the current counter and is **not
retried**; reading and ordinary updates on that counter fail explicitly.
Auto-flush logs the affected key and increments
`distributed_counter.flush_unknown_updates`. Reconcile the value with the
backing store before deliberately calling `SetAsync` or `ResetAsync` to clear
the unresolved state. Do not treat either operation as a safe automatic
replay or use it while the original remote operation may still be in flight.

The buffer and unresolved state are process-local. This is not an
exactly-once, crash-recovery, or network-partition guarantee.

---

## Observability

### OpenTelemetry Metrics (`Wiaoj.DistributedCounter`)

- `distributed_counter.increments` (`Counter<long>`): Total increment calls (tags: `name`, `strategy`). Immediate counters still call storage when an increment listener throws, except for cancellation or out-of-memory exceptions.
- `distributed_counter.flushes` (`Counter<long>`): Total background flush runs.
- `distributed_counter.flush_unknown_updates` (`Counter<long>`): Buffered updates withheld from automatic retry because their outcomes are unknown.
- `distributed_counter.flush_duration` (`Histogram<double>` in `ms`): Batch flush execution duration.

### OpenTelemetry Traces (`Wiaoj.DistributedCounter`)

- `FlushBatch`: Activity wrapping the batch update extraction, serialization, and storage execution.
- `SelfHealingDrift`: Event attached to the activity when remote drift is detected.

---

## License

This project is licensed under the MIT License.


### TTL-bound keys without factory retention

For a caller that owns a high-cardinality, expiring key namespace, register the counter as immediate and check the optional factory capability. Normal factory creates and buffering are unchanged.

```csharp
if (counterFactory is IUntrackedImmediateCounterFactory untracked)
{
    var counter = untracked.CreateUntrackedImmediate("window", windowKey);
    await counter.IncrementAsync(1, CounterExpiry.FromMinutes(5), cancellationToken);
}
```

The caller owns TTL and explicit per-key reset. A fresh handle is allocated per call, with no entry added to the factory cache. Handles sharing a physical key on the factory's default storage share its balance. Named keyed, type or custom-factory storage overrides are rejected rather than bypassed or resolved on each acquisition. Keep tracked and untracked ownership in distinct key namespaces. `ResetAllAsync` and background flushing only cover tracked handles; retain ordinary factory creates where that contract is needed. Backend expiration is unchanged, and logical expiry does not imply physical memory reclamation. The default SlidingWindow caller is unchanged.

### Tracked handle retention

The factory keeps one entry per distinct resolved counter key so `ResetAllAsync` and
auto-flush can reach it. High-cardinality keys (per-window keys, for example) therefore
grow process memory until the counter is reset or the factory is cleared. This is
process-local handle retention, separate from backend key expiry and from active
concurrency slots. For a short-lived, expiring key namespace use
`IUntrackedImmediateCounterFactory`: its handles are not retained, and `ResetAllAsync`
does not cover them.


## Opt-in atomic multi-key increment: in-memory provider

The shipped in-memory provider exposes `IAtomicCounterIncrementStorage` as an
optional low-level capability on its `ICounterStorage`. Discover it by type
before dispatch; unsupported providers, including StackExchangeRedis, do not
run a sequential fallback. This is deliberately separate from the buffered
per-item `BatchIncrementAsync` and its partial outcome contract.

Callers supply up to 64 resolved physical keys in the **same storage instance**.
Duplicates and uninitialized keys are rejected. Signed deltas, including zero,
are accepted. Empty input is a no-op. Exact Int64 sums and new expirations are
validated before publication using one provider clock sample taken before
acquiring the storage gate. Persistent keys have no deadline; a finite TTL may end at `DateTimeOffset.MaxValue`. Existing live keys
retain their absolute expiration; new or expired keys get the supplied TTL.
A successful response writes committed values in input order. An ordinary
preflight failure or cancellation before publication changes neither values,
TTLs nor the result buffer. Cancellation is checked around acquisition of the
synchronous gate and before publishing, but it does not interrupt a blocked wait.

Scalar reads/writes and both `GetManyAsync` overloads share the in-memory
publication gate. A single `GetManyAsync` cannot see part of an atomic group,
but it can interleave with independent scalar writes. Separate calls also
do not form a multi-key snapshot. Buffered flushes still
publish per-item outcomes. This is process-local, not a persistence,
distributed transaction, cross-store routing, or bounded ceiling API.
Process termination and fatal runtime failures are outside this guarantee.


## Opt-in atomic counter ceilings: in-memory provider

Use `IAtomicCounterGroupLimitStorage` when related counters must all admit one
logical request. It applies the same resolved-key, expiry, limit of 64 keys
and publication rules as the unbounded capability. The ceiling is inclusive
and is checked against the resulting signed Int64 value. An existing value
already over a ceiling only admits an update whose result is within the
ceiling. The first rejection in input order reports whether arithmetic
overflowed or the ceiling would be exceeded. A rejection changes no value,
deadline or output slot. Provider faults are not quota rejections.

```csharp
// Resolve all three physical keys to the same provider before selecting the capability.
if (resolvedStorage is not IAtomicCounterGroupLimitStorage limits)
    throw new NotSupportedException("Atomic quota groups are not supported by this provider.");

CounterLimitUpdate[] charges = [
    new(rootKey, 1, 500, CounterExpiry.FromMinutes(1)),
    new(tenantKey, 1, 80, CounterExpiry.FromMinutes(1)),
    new(userKey, 1, 10, CounterExpiry.FromMinutes(1))
];
CounterValue[] values = new CounterValue[charges.Length];
CounterGroupLimitResult result = await limits.TryIncrementAtomicallyAsync(charges, values, cancellationToken);
// result.IsAllowed means all three charges applied. Rejection identifies the first denying key.
```

The current Redis string provider exposes neither atomic group capability.
Do not infer group support from single-key limits, batch outcomes, Lua
execution isolation or the Redis server version. The in-memory method does
not flush pending buffered deltas or route across factory scopes; use the
resolved authoritative storage only. Existing per-item/buffered behavior
remains unchanged.

## Opt-in atomic transfers: in-memory provider

For an inventory reservation, resolve the available and reserved keys to the
same storage instance. Only use the transfer capability when that instance
advertises it; do not fall back to a debit followed by a separate credit.

```csharp
if (resolvedStorage is not IAtomicCounterTransferStorage transfers)
    throw new NotSupportedException("Atomic transfer is not supported by this provider.");

CounterTransfer move = new(availableKey, reservedKey, 3, SourceMinimum: 0,
    DestinationCeiling: 50, DestinationInitialExpiry: CounterExpiry.FromMinutes(10));
CounterValue[] committedValues = new CounterValue[2];
CounterTransferResult result = await transfers.TryTransferAsync(move, committedValues, cancellationToken);
```

The source must exist and be live at the single InMemory clock sample taken
before waiting for the publication gate. Liveness is not re-evaluated at
physical publication. Both live counters keep their absolute
deadlines; a missing or expired destination starts at zero with the given
initial expiry. The source floor and optional destination ceiling are inclusive,
and values and amount use exact signed Int64 arithmetic. Both keys and both
output slots are unchanged on a known rejection or pre-commit cancellation.
Use the returned key and reason to distinguish an absent source, insufficient
available units, a full destination, or an unrepresentable value.

This does not flush buffers, cross storage instances, or deduplicate retries.
Do not automatically replay an indeterminate submitted mutation. The scalar
Redis adapter does not offer this capability.

## Opt-in consistent snapshots: in-memory provider

After resolving physical keys to one storage instance, query for
`IConsistentCounterReadStorage`. Never substitute independent `GetAsync` calls
when an atomic view is required. The result contains up to 64 distinct keys
in input order. A null slot is missing or expired; a stored zero is present.
Pending local buffered writes are not included and are not flushed.

A first nonempty snapshot enables write version tracking for that storage
instance. Instances that use neither snapshots nor the internal receipt lane
do not update a version.
The in-memory provider obtains one clock sample outside its exclusive
publication gate. An unchanged write version under the gate proves that the
entire stored view corresponds to the sample; a racing write invalidates the
attempt. After eight attempts the provider returns `Contended` without writing
the result. This can occur even when a competing mutation ultimately rejected.
The existing `GetManyAsync` operations remain ordinary batch reads. They fence
atomic multi-key writes, but can still interleave with independent scalar writes
and conflate a missing value with zero. The scalar Redis adapter does not
advertise this snapshot capability.

The internal Redis grouped lane can also snapshot a single already-owned packed
group on its primary. It requires Redis 7 or later and ACL access covering that
group key and the read command `EVAL_RO`; the script calls only `TIME`, `TYPE`,
`STRLEN` and `GET`. It does not need `SET`, expiry changes or script-load
permissions for this read. If read-only scripting is unavailable or denied, the
read reports unavailable. It does not redirect, load/replay the script via a
cache, use a replica, or fall back to mutating or per-key reads. Cancelling the
wait does not undo an already-dispatched read and does not resend it.
This private path does not register a public Redis snapshot capability.
