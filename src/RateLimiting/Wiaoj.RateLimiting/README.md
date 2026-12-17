# Wiaoj.RateLimiting

Core execution runtime, algorithms, policy orchestration, and resilience decorators for the `Wiaoj.RateLimiting` library.

This package contains the concrete rate limiting algorithm engines, policy registration builders, in-memory state stores, distributed coordination via `Wiaoj.DistributedCounter`, and OpenTelemetry diagnostics.

---

## Installation

```bash
dotnet add package Wiaoj.RateLimiting
```

---

## Included Algorithms

### 1. `FixedWindowRateLimiter` (Distributed / Storage-Backed)
- Counts operations against a fixed time window using `IDistributedCounter.TryIncrementAsync`.
- Operates atomically in a single round-trip against the configured storage backend (Redis Lua script or In-Memory CAS).

### 2. `SlidingWindowRateLimiter` (Distributed / Storage-Backed)
- Approximates a sliding lookback window by blending the previous window's count with the current window based on elapsed time weight.
- Speculatively increments the current counter and executes a rollback decrement if the estimated total exceeds the limit.

### 3. `GcraRateLimiter` (Distributed / Storage-Backed)
- Implements the Generic Cell Rate Algorithm (GCRA) by tracking a single Theoretical Arrival Time (TAT) in UTC ticks.
- Executes an optimistic Compare-And-Swap (CAS) retry loop via `IDistributedCounter.TryCompareExchangeAsync` to ensure atomicity across multi-node clusters.

### 4. `TokenBucketRateLimiter` (In-Memory)
- Tracks token capacity and continuous refill rate in local memory using `ConcurrentDictionary` and atomic CAS updates.
- Absorbs sudden bursts up to capacity, then throttles to the steady refill rate.

### 5. `SlidingWindowLogRateLimiter` (In-Memory)
- Maintains an in-memory timestamp log per key, evicting expired entries on each acquisition.
- Guarantees exact rolling lookback evaluation with no window boundary burst anomalies.

### 6. `LeakyBucketQueueRateLimiter` (In-Memory / Traffic Shaping)
- A traffic shaper that holds admitted requests inside `TryAcquireAsync` using `TimeProvider.Delay` until their scheduled turn arrives.
- Rejects requests immediately only when the maximum queue backlog capacity is exceeded.
- Automatically rolls back backlog reservations if the caller's `CancellationToken` is triggered during wait.

### 7. `CompositeRateLimiter`
- Evaluates an ordered sequence of algorithm tiers.
- A request is permitted only if all configured tiers allow it. Returns the minimum remaining capacity when all tiers admit. On the first denial, returns that tier's decision and `RetryAfter` unchanged; later tiers are not called, and the composite does not refund permits spent by earlier tiers.

---

## Dependency Injection Setup

### Configuring Named and Typed Policies

```csharp
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting;
using Wiaoj.RateLimiting.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

// 1. Configure underlying counter backend
builder.Services.AddDistributedCounter(dc => dc.UseInMemory());

// 2. Configure rate limiting policies
builder.Services.AddWiaojRateLimiting(limiter => {
    // Named policy: Fixed window for auth
    limiter.AddPolicy("auth", policy => {
        policy.UseFixedWindow(limit: 5, window: TimeSpan.FromMinutes(1))
              .WithFailOpen();
    });

    // Named policy: Burst-tolerant GCRA for searches
    limiter.AddPolicy("search", policy => {
        policy.UseGcra(limit: 20, period: TimeSpan.FromSeconds(1))
              .WithNegativeCaching();
    });

    // Strongly-typed policy for payments
    limiter.AddPolicy<PaymentPolicy>(policy => {
        policy.UseTokenBucket(capacity: 10, window: TimeSpan.FromMinutes(1));
    });

    // Multi-tier composite policy
    limiter.AddPolicy("tiered_api", policy => {
        policy.UseComposite(
            tier1 => tier1.UseFixedWindow(limit: 10, window: TimeSpan.FromSeconds(1)),
            tier2 => tier2.UseSlidingWindow(limit: 1000, window: TimeSpan.FromHours(1))
        );
    });

    // Default fallback policy
    limiter.UseDefaultPolicy(policy => {
        policy.UseFixedWindow(limit: 100, window: TimeSpan.FromMinutes(1));
    });
});
```

---

## Per-Policy Storage Routing

Choose counter storage explicitly when the policy uses a counter-backed algorithm:

```csharp
services.AddWiaojRateLimiting()
    .ConfigureCounters(counters => counters.UseInMemory())
    .AddPolicy("login", policy => policy.UseFixedWindow(10, TimeSpan.FromMinutes(1)));
```

Alternatively, keep an existing standalone `AddDistributedCounter(...)` setup or
supply your own `IDistributedCounterFactory`. Do not combine the two setup
entry points. In-memory counters live in one service provider and do not enforce
a shared quota across replicas. `UseTokenBucket` stores its own state and does
not need counter registration.

In a hosted app, `ConfigureCounters(...)` enables startup checks for directly configured
`UseFixedWindow`, `UseSlidingWindow` and `UseGcra` policies, including the default
policy. That check requires a counter factory and, when you use the explicit
builder helper, verifies that default and referenced keyed storage services were
registered. Standalone registrations keep their existing behavior unless you opt in with
`ValidateCounterPoliciesOnStart()`. Use it only when the app intends to run the
configured built-in policies, not merely when registering a custom limiter.
Standalone factory registrations can provide their own storage;
a missing stock default in that path is reported when the policy is used.
Validation does not construct storage, connect to Redis or invoke custom
algorithm or composite-tier callbacks. The helper rejects an existing counter
setup; it does not intercept registrations added directly to DI afterward.

By default, distributed algorithms (`FixedWindow`, `SlidingWindow`, `Gcra`) route counter operations to the global storage configured in `AddDistributedCounter`.

Specific policies can be routed to dedicated storage instances, keyed Redis multiplexers, or custom database backends directly within the policy builder:

```csharp
builder.Services.AddWiaojRateLimiting(limiter => {
    // Route authentication rate limiting to an isolated storage
    limiter.AddPolicy("auth", policy => {
        policy.UseFixedWindow(limit: 5, window: TimeSpan.FromMinutes(1))
              .UseKeyedStorage("security-redis")
              .WithFailOpen();
    });

    // Route billing rate limiting to a custom database backend
    limiter.AddPolicy("billing", policy => {
        policy.UseGcra(limit: 100, period: TimeSpan.FromHours(1))
              .UseStorage<PostgresCounterStorage>();
    });
});
```

---

## Resilience Decorators

Decorators can be chained onto any policy in the builder:

### `WithFailOpen()` (`ResilientRateLimiter`)
Catches exceptions from the underlying algorithm, not just storage or network exceptions, and allows the request through with `RateLimitDecision.Allowed()` while logging an error. `OperationCanceledException` propagates. Use this only if the policy explicitly allows traffic when admission is unknown. For a strict shared quota, see the [two-process Redis example](../../../tests/RateLimiting/Wiaoj.RateLimiting.Tests.RedisComposition/README.md): its host distinguishes a confirmed quota denial (429) from storage failure or uncertain spend (503, no `Retry-After`).

### `WithNegativeCaching()` (`NegativeCacheRateLimiter`)
Remembers denied keys in an in-memory `ConcurrentDictionary` for the duration of their `RetryAfter` window. Subsequent requests during the penalty period are rejected immediately in local RAM without making network round-trips to remote storage.

---

## Observability

### OpenTelemetry Metrics (`Wiaoj.RateLimiting`)

Subscribe to the meter in OpenTelemetry configuration:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(metrics => {
        metrics.AddMeter("Wiaoj.RateLimiting");
    });
```

- `rate_limit.decisions` (`Counter<long>`): Number of decisions evaluated, tagged with `rate_limit.policy`, `rate_limit.algorithm` and `rate_limit.decision` (`allowed` / `denied`).
- `rate_limit.cost.consumed` (`Counter<long>`): Total units consumed by permitted requests, tagged with `rate_limit.policy` and `rate_limit.algorithm`.
- `rate_limit.queue.wait_duration` (`Histogram<double>` in `ms`): Time requests spent suspended in `LeakyBucketQueueRateLimiter`.

### Tracing (`Wiaoj.RateLimiting`)

`IRateLimiter.TryAcquireAsync` emits a `rate_limit.acquire` span tagged with `rate_limit.policy`, `rate_limit.key`, `rate_limit.cost`, `rate_limit.decision`, `rate_limit.remaining`, and `rate_limit.retry_after_ms` when denied.

A denial is deliberately **not** an `Error` status: exceeding a quota is the limiter working as designed and is returned as a value rather than thrown, so the operation did not fail. `StartActivity` returns `null` when nothing is subscribed, so tracing costs nothing until a listener is attached.

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource("Wiaoj.RateLimiting"));
```

### Logging

Source-generated structured log messages are emitted under the `Wiaoj.RateLimiting` category for decision outcomes, queue delays, speculative rollbacks, and storage failure fallbacks.

---

## License

This project is licensed under the MIT License.
### Sliding-window log retention

The in-process sliding-window log prunes idle keys automatically, including keys that only received denied requests.
Maintenance examines up to 256 tracked keys per tick, with a tick interval of one quarter of the window clamped to
1–30 seconds. Larger key sets can need multiple ticks; this is not a hard cap on keys that still have live quota state.
A timestamp exactly at the rolling-window boundary still counts, even during cleanup. No Redis or policy changes apply.

### Opt-in counter-store timeout and cooldown

Create one `RateLimitStoreGuard` per counter store to share the cooldown among
all its policies. Pass it to `WithStoreFailureGuard(guard)` when constructing
those policies. Supply the clock, asynchronous wait bound, positive cooldown
and a predicate specific to that backend's failures. Do not add an outer
`WithFailOpen()` if you want only those selected failures to fall back.

While paused, requests are allowed without a confirmed count; a missing or
late count is not a quota guarantee. At cooldown expiry, one request per guard
can probe the store. Other requests still fail open while the probe is active.
An acknowledged quota decision, even a denial, restores normal checks. A
classified probe failure starts another cooldown. Results from older in-flight
requests cannot reopen a recovered guard.

Caller cancellation propagates rather than failing open. A backend-originated
cancellation counts as a store failure only when the configured predicate
accepts it. The guard does not retry a timed-out acquisition and cancellation
of its backend work is best effort. If it stops waiting on a probe, the probe
slot stays occupied until that operation actually completes, and its late
result is ignored. A permanently hung probe keeps this opt-in guard in
fail-open mode rather than starting additional backend calls. Observe `rate_limit.store.fail_open`, tagged by policy and
cause, before opting a policy into this availability tradeoff.


### Ordered policies with different keys

A worker can call the same ordered tier API as ASP.NET Core:

```csharp
RateLimitTierDecision result = await limiter.TryAcquireTiersAsync(
    [new("client", clientId), new("organization", organizationId)],
    cost: 1,
    cancellationToken);

if (!result.Decision.IsAllowed) {
    // Handle denial using this worker's retry or queue policy.
}
```

The first denial ends evaluation. Earlier successful tiers are not rolled
back. The result identifies the denying policy, not the counter key, and
contains the deciding tier's remaining quota rather than a combined quota.
