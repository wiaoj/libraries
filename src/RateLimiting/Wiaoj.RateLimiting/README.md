# Wiaoj.RateLimiting

Core execution runtime, algorithms, policy orchestration, and resilience decorators for the `Wiaoj.RateLimiting` library.

This package contains the concrete rate limiting algorithm engines, policy registration builders, in-memory state stores, distributed coordination via `Wiaoj.DistributedCounter`, and OpenTelemetry diagnostics.

---

## Installation

```bash
dotnet add package Wiaoj.RateLimiting
```

---

## Mixing time quotas and concurrency

Choose a request policy for time limits, concurrency or both. Its asynchronous
result always gives you a disposable permit or a rejection. Time-only requests
reuse a no-op permit. Disposal never restores spent quota.

| Registration | Meaning | Resolve |
| --- | --- | --- |
| `AddPolicy("total", p => ...)` | Named algorithm with a caller-supplied string key | `IRateLimiter` |
| `AddPolicy<Upload>(p => ...)` | Default request policy configured immediately | `IRequestLimiter<Upload>` |
| `AddPolicy<Upload>()` | Default request policy, one per request type | `IRequestLimiter<Upload>` |
| `AddPartitionedPolicy<Upload>(p => ...)` | Default standalone time rules | `IPartitionedRateLimiter<Upload>` |
| `AddConcurrencyPolicy<Upload>(p => ...)` | Default synchronous permits | `IConcurrencyLimiter<Upload>` |

`Upload` supplies the data for selectors. The request type chooses the singleton policy.
`PartitionBy` chooses the balance within it. A default request policy derives
its storage identity from the assembly name and request type. Closed generic
arguments include their assembly names recursively, excluding assembly versions.
Changing this identity starts a new counter balance for generic defaults. Keep the request type and assembly identity stable across deployments that share a quota. The prefix `__request:` is reserved.

```csharp
services.AddWiaojRateLimiting(rate => {
    rate.ConfigureCounters(c => c.UseInMemory());
    rate.AddPolicy<Upload>().MaxConcurrency(8).UseFixedWindow(100, TimeSpan.FromMinutes(1));


});
var standard = provider.GetRequiredService<IRequestLimiter<Upload>>();
```

The default also supports `rate.AddPolicy<Upload>((sp, p) => p.MaxConcurrency(sp.GetRequiredService<Limits>().Capacity))`.
The callback and fluent forms below register the same default policy. Choose one per request type.

```csharp
rate.AddPolicy<Upload>(p => p.UseFixedWindow(100, minute));
// Equivalent fluent alternative
// rate.AddPolicy<Upload>().UseFixedWindow(100, minute);
```

**Breaking change for marker users.** Generic `AddPolicy<T>` always treats `T` as
request data. Old marker calls may still compile but now register a request
policy with a shared root. To preserve a per-client string key, use
`AddPolicy("LoginPolicy", ...)` and `IRateLimiter.TryAcquireAsync("LoginPolicy", clientId, ct)`.
For typed requests, select the client explicitly with `PartitionBy(x => x.ClientId)`
and resolve `IRequestLimiter<T>`. Rebuild consumers against the new contracts.

Use a separate registration block like the following to mix standalone and nested policies.

```csharp
var minute = TimeSpan.FromMinutes(1);
services.AddWiaojRateLimiting(rate => {
    // Time only. Resolve IPartitionedRateLimiter<Upload>.
    rate.AddPartitionedPolicy<Upload>(p => p.UseTokenBucket(60, minute));

    // Concurrency only. Resolve IConcurrencyLimiter<Upload>.
    rate.AddConcurrencyPolicy<Upload>(p => p.MaxConcurrency(8));

    // Mixed. Register existing counter algorithms and reference them by name.
    rate.ConfigureCounters(c => c.UseInMemory());
    rate.AddPolicy("total", p => p.UseFixedWindow(100, minute));
    rate.AddPolicy<Upload>(root => {
        root.MaxConcurrency(8).UsePolicy("total")
            .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException);
        root.PartitionBy(x => x.Tenant, tenant => {
            tenant.MaxConcurrency(2).UseSlidingWindow(10, minute);
            tenant.PartitionBy(x => x.User).UseTokenBucket(1, minute).MaxConcurrency(1);
        });
    });
});

public sealed record Upload(string Tenant, int User);
```

```csharp
var limiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
var result = await limiter.TryAcquireAsync(request, cost: 1, cancellationToken);
switch (result) {
    case IConcurrencyPermit permit:
        using (permit) {
            await UploadAsync(request, cancellationToken);
        }
        break;
    case RateLimitRejection rejection:
        Console.WriteLine($"Rule {result.RejectedScope} refused: {rejection.Reason}");
        break;
}
```

### Explicit store decisions for named rules

A named rate-only rule propagates exceptions unless you opt in at the
store-backed algorithm boundary (fixed/sliding windows and GCRA):

```csharp
rate.AddPolicy("strict-tenant", rule => rule
    .UseFixedWindow(100, TimeSpan.FromMinutes(1))
    .OnStoreFailure(StoreFailureBehavior.FailClosed, error => error is TimeoutException));
```

`FailClosed` reports `StoreUnavailable` without guessing a retry time.
`FailOpen` allows the operation with unknown balance.
`Propagate` leaves the original exception unchanged. A confirmed limit
decision is not classified. Caller cancellation and fatal errors propagate.
The hook never retries or refunds an uncertain debit and does not turn a
hard shared quota into a local one. An approximate local rule can be
configured explicitly where approximation is acceptable.

Apply `OnStoreFailure` immediately after choosing the store-backed algorithm,
before any decorator that does not expose its store calls. Choose this hook
or the older shared `RateLimitStoreGuard` for an individual rule, not both.
The existing guard is deliberately permissive, bounds the asynchronous wait,
skips the store during cooldown and retains its single recovery probe until the
in-flight operation settles; it is not a strict admission guarantee. Its default
behavior and the broader `WithFailOpen()` decorator remain unchanged.

### Evaluation and ownership

1. Resolve active `When` predicates and partition keys once. Invalid keys and
   selector exceptions fail before state changes. The limits are eight levels
   below the root and 64 scopes including conditions and structural nodes.
2. Reserve one local slot at every matching concurrency rule together. The
   positive `cost` applies only to time quotas. A busy scope consumes no quota.
3. With those permits held, charge time rules in preorder, parent first, then
   sibling branches in declaration order. No policy lock is held during I/O.
   `RejectedScope` is the zero-based preorder index, including skipped branches
   in the numbering. In the example, total is 0, tenant is 1 and user is 2.
   A quota refusal preserves its reason, remaining balance and retry advice.
   Permit saturation has no retry estimate. Two rejected acquisitions with
   different scopes compare unequal. Compare their extracted `RateLimitRejection`
   values to ignore the scope.
4. On refusal, exception or cancellation before ownership transfer, the limiter
   disposes the reservation. If a provider ignores cancellation, the reservation
   stays held until its call settles. Once admitted, only disposal returns the
   slots. Copies share the same idempotent permit. Earlier debits remain spent,
   including when a later scope fails. There is no atomic multi-counter debit.

### Reusable named rules

```csharp
rate.AddPolicy("minute", p => p.UseFixedWindow(100, minute));
rate.AddPolicy<Upload>(p => p.MaxConcurrency(8).UsePolicy("minute"));
var premium = provider.GetRequiredService<IRequestLimiter<Upload>>();
```

`UsePolicy("minute")` looks up the configured rule in `IRateLimiter`. A missing rule throws `KeyNotFoundException` when the typed limiter is first resolved. All three typed families support fluent configuration, callbacks and provider callbacks. Migrate old named DI registrations to a single policy per request type; use distinct request types for distinct workloads.

### Storage and failure behavior

`UsePolicy` resolves an existing named algorithm at singleton activation. Each
named algorithm receives a separate key containing the request policy digest,
rule index and full partition path. The same named algorithm can serve multiple
scopes without pooling their balances. Keep request policy names unique across request
types and version them when changing the rule tree. Hosts sharing storage and
the same names, rule order and selectors share counter quotas only. Local slots
and inline buckets remain independent per service provider. The sample uses
in-memory counters. Configure counters once if the application already owns them.

Chaining `MaxConcurrency(8).UsePolicy("total")` configures the same scope.
`PartitionBy` creates a child. Its callback overload returns the parent, while
the selector-only overload returns the child for chaining. The example allows
eight active requests overall, two per tenant and one per tenant/user pair.

Each scope accepts up to one time rule and one concurrency rule. Every leaf needs at least one rule. A plain callback validates the tree immediately. The fluent and
`(sp, policy)` overloads finalize on first resolution. Use only singleton-safe
dependencies in the provider callback. Inline buckets support `maxKeys` and
`PruneIdle()`. Named algorithms retain their own storage and cleanup behavior.

By default exceptions propagate. Use `OnStoreFailure` on the same scope as
`UsePolicy`, `UseFixedWindow` or `UseSlidingWindow` to classify provider exceptions explicitly. Choose a narrow predicate.
Fixed window, sliding window and GCRA consult the predicate only around counter
operations before a decision. Rate-limit logging and metrics errors
propagate. When `OnStoreFailure` is configured, the outermost resolved algorithm
must implement `IStoreBackedRateLimitAlgorithm`. The first resolution throws
`InvalidOperationException` for unsupported combinations, including a named
token bucket, `WithFailOpen()` and `WithNegativeCaching()`. Omit the setting
to retain an algorithm's own behavior.

| Behavior | Classified provider exception |
| --- | --- |
| `Propagate` | Rethrow after releasing permits |
| `FailClosed` | Reject with `StoreUnavailable` and no retry estimate |
| `FailOpen` | Record the fallback and continue to subsequent rules |

Request policy metrics use the short request type (for example, `Upload`)
as `rate_limit.policy`. The automatic `rate_limit.request_type` label includes the
assembly and qualified type to distinguish same-named requests. These labels
apply to inline decisions, cost, partition events and store fallback metrics.
Standalone partitioned policies use the same naming convention. Named algorithms
referenced by `UsePolicy` retain their own instrumentation and algorithm name.
Partition values stay out of these labels. The `rq1_` digest remains a storage
identifier. A classified fallback increments exactly one of
`rate_limit.store.fail_open` and `rate_limit.store.fail_closed`, tagged with
the request policy and `rate_limit.failure=classified_failure`.

Cancellation, out-of-memory and unclassified errors propagate. Confirmed denials
always stop evaluation. A decorator that already swallowed an error cannot be
overridden here. Avoid fail-open decorators on strict quotas. A lost response
can mean a debit already happened. The limiter never retries or compensates such
a debit. Metrics describe algorithm calls, including earlier successful debits.

## Typed local concurrency

Use a concurrency policy to limit work that is currently running. Each policy is a singleton per request type and service provider. A call
reserves every applicable limit together. These sample ceilings allow eight
active writes per policy, two per namespace, and one per catalog and locale
within that namespace. Bootstrap writes also share one permit across all
namespaces. Choose values from the capacity of your workload.

```csharp
services.AddWiaojRateLimiting(rate => {
    rate.AddConcurrencyPolicy<Write>(policy => {
        policy.MaxConcurrency(8);
        policy.When(x => x.IsBootstrap, bootstrap => bootstrap.MaxConcurrency(1));
        policy.PartitionBy(x => x.NamespaceId, ns => {
            ns.MaxConcurrency(2, maxActiveKeys: 1024);
            ns.PartitionBy(x => (x.CatalogId, x.Locale)).MaxConcurrency(1);
        });
    });
});

public sealed record Write(string NamespaceId, int CatalogId, string Locale, bool IsBootstrap);
```

Resolve one policy and match the result of the synchronous, fail-fast call.
The caller owns the permit once granted. Hold it until the underlying work
finishes, including asynchronous work and exception paths.

```csharp
var limiter = provider.GetRequiredService<IConcurrencyLimiter<Write>>();
switch (limiter.TryAcquire(request, cancellationToken)) {
    case IConcurrencyPermit permit:
        using (permit) {
            await WriteAsync(request, cancellationToken);
        }
        break;
    case RateLimitRejection rejection:
        Console.WriteLine(rejection.Reason);
        break;
}
```

- `ConcurrencyLimitReached` means the selected key has no permits left.
  `PartitionLimitReached` means a new key cannot be tracked. Existing keys
  can still acquire up to their own limit. Neither refusal estimates a delay.
- The last release immediately removes its key. The default bound is 4,096
  active keys. Partition selectors use the same validated key types and
  encoding as typed rate quotas, including pairs such as `(x.CatalogId, x.Locale)`.
- A token observed as canceled before admission throws. After grant, cancellation
  does not prove that the work stopped. Only disposal returns capacity.
  Copies of the result refer to the same permit. Repeated disposal is safe.
- The plain callback validates immediately. Fluent configuration validates on
  resolution. The `(sp, policy)` callback runs once per singleton and should use
  application-wide dependencies. Selectors must be safe for concurrent calls.
- The root and intermediate scopes may omit a limit. Every leaf must set one.
  Siblings add independent constraints. The depth limit is eight partition or condition levels
  and the scope limit is 64 including the root. Each rule bounds its active
  full paths across all parents.
- Selectors run before admission. Under a single policy lock the limiter
  checks every required slot before reserving any. A late refusal leaves all
  counts untouched. Disposal returns the entire reservation under that same
  lock using the original keys, even if the request changes.
- Atomicity covers one local policy instance. Separate policies, processes and
  time quotas do not share a transaction. No external store or timer is needed.
- The typed `PartitionBy` methods now return or pass `IConcurrencyPartitionBuilder<TRequest>`
  so nested selectors receive the original request type. Recompile consumers built
  against the initial #616 branch. Explicit callback parameters should use the
  generic type or let the compiler infer it. The original `LocalConcurrencyLimiter`
  overloads remain available.

## Conditional rules

`When(predicate, configure)` adds a branch to either a concurrency policy or
a typed token-bucket policy. It returns the parent builder. A root condition
shares one rule across the policy. Inside a partition it inherits that full
path. For example, the following quota adds a separate bootstrap bucket per tenant.

```csharp
rate.AddPartitionedPolicy<Write>(root => {
    root.UseTokenBucket(100, TimeSpan.FromMinutes(1));
    root.PartitionBy(x => x.NamespaceId, tenant =>
        tenant.When(x => x.IsBootstrap, branch =>
            branch.UseTokenBucket(5, TimeSpan.FromMinutes(1))));
});
```

Every matching branch adds constraints alongside its ancestors and siblings.
A false branch skips all descendant selectors and predicates and creates no
keys. Predicates run during key resolution, before any reservation or debit.
Keep them thread-safe and free of side effects. Exceptions propagate.
Branches count toward the same depth and scope bounds as partitions.

Concurrency reserves all matching limits together. Disposal uses the original
match snapshot. Time quotas charge in declaration order after their ancestors,
so a later refusal leaves earlier debits in place. With no applicable limits,
concurrency returns a disposable permit holding no slots and the token policy
allows the request with an unknown balance.

## Typed requests and nested partitions

Use a named partitioned policy when a quota covers several parts of a request.
This first implementation uses local token buckets. Each service provider has
its own state. Every call to the same singleton shares the root bucket.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting;

ServiceCollection services = new();
services.AddWiaojRateLimiting(rl => rl.AddPartitionedPolicy<Request>(root => {
    TimeSpan minute = TimeSpan.FromMinutes(1);
    root.UseTokenBucket(100_000, minute);
    root.PartitionBy(x => x.TenantId, tenant => {
        tenant.UseTokenBucket(1_000, minute, maxKeys: 500);
        tenant.PartitionBy(x => x.UserId).UseTokenBucket(100, minute, maxKeys: 10_000);
    });
    root.PartitionBy(x => (x.CatalogId, x.Locale)).UseTokenBucket(500, minute);
}));

using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
var limiter = provider.GetRequiredService<IPartitionedRateLimiter<Request>>();
RateLimitDecision decision = await limiter.TryAcquireAsync(new Request("A", 1, 42, "tr"));

record Request(string TenantId, int UserId, int CatalogId, string Locale);
```

User 1 has separate buckets in A and B. The catalog/locale rule spans tenants.
Move the user rule directly under the root to share a user's quota across tenants.
For a single shared quota, call only `root.UseTokenBucket(...)`. Structural
nodes may omit the bucket. Every leaf requires one and each scope allows at most one.

### Registration and charging

- The DI identity is the request type and ordinal policy name. Duplicate pairs
  throw. Request policies and named algorithms have separate registrations.
- The ordinary callback validates and seals the tree at registration. Fluent
  `AddPartitionedPolicy<Request>().UseTokenBucket(...)` seals on first
  resolution. The provider callback `(sp, root) => root.UseTokenBucket(sp.GetRequiredService<Limits>().Capacity, minute)`
  runs and validates at singleton activation. Resolve only singleton dependencies
  there. Pass per-request data through `Request`. Enable DI scope validation.
- Selectors must be thread-safe. The limiter resolves every key before charging.
  Missing or invalid data throws without spending quota. Ancestors charge first,
  followed by sibling subtrees in declaration order. The first denial stops
  charging and earlier charges stand, including on cancellation. Success reports
  the smallest remaining balance. Separate scopes do not form an atomic transaction.

### Identity and limits

Names and string components are nonblank, strictly valid UTF-8, up to 256 bytes
each. They preserve case, whitespace and Unicode composition. Apply domain
normalization in the selector if needed. Selectors accept `string`, `int`, `long`,
`Guid` and two-element value tuples of these scalars. The tree permits eight
partition or condition levels below the root and 64 scopes including the root.

The stable storage namespace is the explicit policy name. Keep names unique
across schemas and version them when changing selectors or declaration order.
The v1 root is uppercase hex SHA-256 of UTF-8 `rl1:` followed by the name.
A condition inherits its parent digest and has independent per-rule state.
Each partition child hashes the 64 ASCII bytes of its parent's hex digest, one byte
for its preorder index (root 0), one byte for arity (1 or 2), then each
type-tagged scalar. Tags 1–4 encode UTF-8 with a two-byte byte count, signed
32-bit integer, signed 64-bit integer and 16-byte GUID respectively. All
multi-byte fields use big-endian order. This makes paths reproducible across
processes without depending on assembly names or local hash codes.

Each bucket rule tracks up to `maxKeys` distinct full paths across all parents
(default 4,096, root always one). The policy bound is the sum of those limits,
14,597 buckets in this example. Structural nodes retain no keys. At capacity
an unseen path is denied with a retry estimate until the oldest bucket is safe
to remove. Live paths can still spend. Each acquisition reclaims at most one
idle entry per visited rule after a full refill window since the last successful
charge. Call `limiter.PruneIdle()` to drain all eligible entries during quiet
periods. Cleanup and charging share a per-rule lock. No timer is required.
Rules do not own one another's entries: reclaiming an ancestor never evicts a
descendant, and an unexpired descendant keeps its own quota when an ancestor
expires. After a denial, ancestors already charged are reclaimed on their own
expiry; no branch placeholder survives. Concurrent `PruneIdle()` and
reacquisition serialize per rule.
Each completed partitioned request records one `rate_limit.decisions` measurement.
Only accepted requests contribute their cost once to `rate_limit.cost.consumed`.
A later denial still leaves earlier bucket charges in place. The counter measures
accepted request cost, so it cannot be used to reconstruct individual balances.
The `rate_limit.partition.events` counter tags each `pruned` or `saturated` outcome
with `rate_limit.policy`. Selector values stay out of telemetry.

If the cost exceeds a token bucket's capacity, even a full refill cannot admit
it. Both standalone and partitioned token buckets return the current whole-token
balance and a null `RetryAfter` without debiting that bucket.

## Rejection reasons

Inspect `decision.RejectionReason` or match the decision directly with `decision is RateLimitRejection rejection`. A missing delay only means that no estimate was supplied.

| Reason | Meaning |
| --- | --- |
| `QuotaExceeded` | Insufficient quota for this request at evaluation time |
| `CostExceedsCapacity` | The cost exceeds the configured maximum. Reduce it or change the policy before retrying |
| `PartitionLimitReached` | No free slot for a new active key |
| `ConcurrencyLimitReached` | All permits for this key are in use |
| `StoreUnavailable` | A provider explicitly denied admission because storage was unavailable. Existing fail-open decorators still allow |
| `AcquisitionCanceled` | A token bucket, leaky bucket or GCRA update loop returned a denial on cancellation before committing. Cancellation exceptions still propagate on throwing paths |
| `Unspecified` | Legacy or unclassified denial |

All seven built-in algorithms omit retry advice for oversized costs. Fixed window,
sliding window, sliding log and GCRA skip storage in this case and report an unknown balance.
The local concurrency overload `TryAcquire(key, out lease, out decision, cancellationToken)`
reports permit and active-key limits separately. Dispose every acquired lease.

## Non-consuming headroom

Check a named algorithm for `IRateLimitHeadroom` before calling `PeekAsync`.
The answer is a snapshot, never a permit or a promise that a subsequent
acquisition will succeed. Cancellation and provider read failures propagate.

| Algorithm | Remaining | ResetAfter |
| --- | --- | --- |
| Named local token bucket | Whole tokens available at the current monotonic time | Time to a full refill assuming no further spend; zero if full |
| Weighted sliding window | Whole units left under the current weighted estimate | Time until the next window boundary, when the estimate is reevaluated; not necessarily full quota |
| Exact sliding log | Limit less the cost of unexpired entries | Time until the oldest live entry stops counting; zero when no entry is live |
| GCRA | Whole units available from the stored theoretical arrival time | Time until a full burst is available; zero when the stored time is already past |
| Redis token bucket | Whole units from the shared fixed-point credit, read on the Redis primary clock | Time to a full refill; zero when full |

Read cost is not uniform. In the sample measurements the local token bucket and
exact sliding log allocate nothing per read, while the weighted sliding window
and GCRA allocate through their counter-backed paths; the sample README records
the measured ns and bytes. The Redis token bucket requires a live primary and is
measured by the Redis composition test when it runs.

The token bucket reads one in-memory key in constant time. It does not create
unknown keys, store refill updates, extend a lifetime or emit admission metrics.
A sliding-window snapshot reads two counters without spending; the currently
tracked counter factory may retain handles for those reads. The exact sliding
log reads and prunes nothing, and a new key at the tracking cap reports zero
remaining without reclaiming an entry. GCRA reads one stored value without
writing it. The Redis token bucket uses `EVAL_RO` on the primary and does not
create, spend or renew a key; see its package README for the required Redis
version and permissions.

These readings are not exposed, deliberately:

| Algorithm | Why there is no reading |
| --- | --- |
| Fixed window | The counter contract has no non-creating TTL read, and expiry is stored by the provider on the first confirmed charge; a wall-clock remainder would be wrong. |
| Leaky queue | Queue debt and position are read internally for decisions, but the type does not expose a headroom contract; a wait in progress is not a permit to report. |
| Composite | There is no aggregation contract. One tier without headroom makes the result incomplete, and peeking tiers separately would not match the composite's spent-permit order. |
| Typed policy trees | The partitioned surface exposes decisions per request, not a per-rule headroom reading; nested rules would each need their own answer. |

A reading never grants admission. Decorators can choose whether to preserve the
capability; a named policy that supports headroom only reports it when the
resolved decorator chain forwards it.

## Included Algorithms

### 1. `FixedWindowRateLimiter` (Distributed / Storage-Backed)
- Counts operations against a fixed time window using `IDistributedCounter.TryIncrementAsync`.
- Operates atomically in a single round-trip against the configured storage backend (Redis Lua script or In-Memory CAS).

### 2. `SlidingWindowRateLimiter` (Distributed / Storage-Backed)
- Approximates a sliding lookback window by blending the previous window's count with the current window based on elapsed time weight.
- Reads the previous bucket, then applies its exactly rounded weighted contribution to the budget for one atomic bounded increment of the current bucket. A confirmed denial neither charges the current bucket nor changes its expiration.
- Compared to the earlier speculative approach: typical acceptance still reads once and writes once; a denial that reaches the store is one read plus one bounded check (no compensating write), and an insufficient previous-bucket budget is read-only.
- The previous read and the current write are not a cross-window transaction. A late write to the previous bucket or clock skew may change the estimate. A timeout or cancellation after a submitted debit can leave its effect unknown; the algorithm does not retry or refund it.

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
- Rejects a request that exceeds available backlog. Cancellation can refund the current tail before its slot starts; other scheduled slots are not moved.
- Opt in with `new LeakyBucketQueueRateLimiter(capacity, period, maxTrackedKeys)` or `policy.UseLeakyBucketQueue(capacity, period, maxTrackedKeys)`. A new key denied because the tracking cap is full returns `PartitionLimitReached` without a retry estimate. Live schedule debt or pending waits are never evicted.
- Cold admission at capacity checks a bounded batch of identities. For cleanup without traffic, the owning application can call `PruneIdle()` periodically on the limiter (for named DI policies, resolve it through `IRateLimiter.GetPolicy`). Each pass examines at most 64 identities. No maintenance timer is started.
- `Reset()` clears the current queues for new admissions. Detached queues with previously admitted waits still occupy tracking slots until those waits settle, including across repeated resets.

### 7. `CompositeRateLimiter`
- Evaluates an ordered sequence of algorithm tiers.
- A request is permitted only if all configured tiers allow it. Returns the minimum remaining capacity when all tiers admit. On the first denial, returns that tier's decision and `RetryAfter` unchanged; later tiers are not called, and the composite does not refund permits spent by earlier tiers.

---

## Retained-state boundaries

The limits below apply to one limiter or one compiled policy instance, not to
all instances in a process. They bound logical entries, not process memory or
the allocation cost of incoming requests.

| Local mode | What is bounded | What releases retained state |
| --- | --- | --- |
| Standalone token bucket | Opt-in `maxTrackedKeys`; a full tracker rejects a new key without restoring a live balance. The legacy constructor has no key cap. | A successful charge maintains expiry order. Bounded cold admission may reclaim one fully refilled bucket; the owner can reclaim the idle prefix with `PruneIdle()`. The legacy form retains entries until reset. |
| Leaky-bucket queue | Opt-in `maxTrackedKeys`. This includes detached holders with admitted waits, even after repeated reset. The legacy constructor has no key cap. | Bounded admission at capacity and explicit `PruneIdle()` each examine at most 64 active identities; only drained queues with no pending wait may be retired. Detached slots return at the last settlement. |
| Exact sliding-window log | Opt-in `maxTrackedKeys` on standalone and named policies; legacy logs do not have a key cap. | Successful acquisition retains weighted receipts. A timer visits at most 256 identities per tick to retire empty logs; it does not retire keys with live receipts. |
| Typed partitioned / mixed inline token quota | A key cap per configured rule, with one key for a root quota and a configurable child `maxKeys` (default 4,096). Rule caps are independent, not a single shared dictionary. | Inline buckets use the bounded token index; the policy owner's `PruneIdle()` visits each inline bucket rule. Already-consumed quota is not refunded on a later rule's denial. |
| Standalone and typed local concurrency | `LocalConcurrencyLimiter` bounds active keys. Typed concurrency and mixed policies bound active keys per configured permit rule, with one key for a root rule. Both also bound permits per key. | The last lease for a key removes it; inactive keys are not retained and live permits are never evicted. A failed atomic permit reservation creates no partial path. |
| Negative denial cache | Bounded entry count (default 4,096) with a bounded idle sweep. Entries cache operation denials, not authoritative quota. | A read removes its expired denial; insertion at capacity sweeps up to 256 entries from the cursor, reclaims an expired head, then displaces the oldest entry. `PruneIdle()` examines at most 256 entries per call and resumes from a cursor. It is reachable through `IRateLimiter.GetPolicy<NegativeCacheRateLimiter>()` when the negative cache is the outermost decorator; hosts with an idle cache should call it periodically. Eviction cannot restore quota because every miss consults the wrapped algorithm. |

Typed rule trees allow at most 64 scopes including the root and eight partition
or condition levels. For inline time-quota and permit state, the sum of their
configured per-rule caps bounds their respective retained maps. It is not a
bound on counters owned by an external provider. In particular, expiry of
fixed/sliding-window provider entries does not by itself release handles
cached by the counter factory. The provider-backed sliding-window integration
is tracked in [#629](https://github.com/wiaoj/libraries/issues/629); local
`PruneIdle()` does not change counter ownership or defaults.

The deterministic retention fixture drives 2,048 fresh keys per burst across
three controlled-clock waves for standalone token buckets and leaky queues.
It checks logical occupancy, exact released entries and nonempty cleanup
passes, and separately checks 96 detached queue holders under cancellation
and completion. The nested fixture drives 4,096 tenant/user/device acquisitions
against per-rule caps and records peak and retained entries, allocation bytes
and controlled-clock cleanup time. A 50-round concurrent expiry/reacquisition
fixture checks that retained keys stay bounded and a live key's quota decision
does not change. Further fixtures cover ancestor pruning with an unexpired
child, orphan-free cleanup after a denial, and the negative-cache sweep. The
existing sliding-log and concurrency fixtures cover their own state and
controlled races. These are retention regressions with diagnostic memory
output, not a throughput benchmark or RSS evidence.

Retained managed memory after each churn wave, measured once on Windows .NET 11
with a controlled clock as `GC.GetTotalMemory(forceFullCollection: true)` less
the baseline after 2,048 fresh keys per wave. Bounded runs use `maxTrackedKeys`
96; legacy runs have no key cap. These are diagnostic numbers, not a bound,
RSS evidence or a performance threshold:

| Path | Wave | Bounded retained bytes | Legacy retained bytes |
| --- | ---: | ---: | ---: |
| Token bucket | 1 | 9,600 | 323,848 |
| Token bucket | 2 | 9,064 | 652,872 |
| Token bucket | 3 | 9,600 | 1,032,120 |
| Leaky queue | 1 | 1,704 | 487,632 |
| Leaky queue | 2 | 1,704 | 980,496 |
| Leaky queue | 3 | 1,704 | 1,523,584 |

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
    limiter.AddPolicy<PaymentRequest>(policy => {
        policy.PartitionBy(x => x.CustomerId).UseTokenBucket(capacity: 10, window: TimeSpan.FromMinutes(1));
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
// In-memory: one process, no shared quota across replicas.
services.AddWiaojRateLimiting()
    .ConfigureCounters(counters => counters.UseInMemory())
    .AddPolicy("login", policy => policy.UseFixedWindow(10, TimeSpan.FromMinutes(1)));

// Or Redis: the host registers and owns the IConnectionMultiplexer
// (Wiaoj.DistributedCounter.StackExchangeRedis). Pick one entry point, not both.
services.AddWiaojRateLimiting()
    .ConfigureCounters(counters => counters.UseRedisConnection(connection))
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

A local, per-limiter acceleration cache for confirmed quota denials with positive
retry advice. It preserves the original reason, advice countdown, and cost match.
It never caches store unavailability, success or cancellation.

The default is 4,096 entries per limiter; use `WithNegativeCaching(maxEntries: 256)`
to tune that bound. At capacity it sweeps up to 256 entries from the cursor,
reclaims an expired head, and only then drops the oldest live cached denial. That eviction does **not** reset or
credit a counter: the next request must ask the authoritative limiter. Expiry on
access, the bounded `PruneIdle()` sweep and FIFO eviction are timer-free, and
none holds the cache lock across a store call. `PruneIdle()` examines at most
256 entries per call and resumes from a cursor. Reset clears only the cache and
prevents pre-reset requests from repopulating it. The
`rate_limit.negative_cache.evictions` and `rate_limit.negative_cache.cleanups`
counters do not carry request keys.

This bounds denial-cache entries, not backend keys or the state of the algorithm
underneath. In particular, DistributedCounter's tracked handles are owned by the
factory for `ResetAllAsync` and by the buffered flush lifecycle; this cache does
not alter them (#629).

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

`IRateLimiter.TryAcquireAsync` emits a `rate_limit.acquire` span tagged with `rate_limit.policy`, `rate_limit.cost`, `rate_limit.decision`, `rate_limit.remaining`, and `rate_limit.retry_after_ms` when denied.

A denial is deliberately **not** an `Error` status: exceeding a quota is the limiter working as designed and is returned as a value rather than thrown, so the operation did not fail. `StartActivity` returns `null` when nothing is subscribed, so tracing costs nothing until a listener is attached.

```csharp
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing.AddSource("Wiaoj.RateLimiting"));
```

### Logging

Source-generated structured log messages are emitted under the `Wiaoj.RateLimiting` category for decision outcomes, queue delays and storage failure fallbacks.

---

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


### Atomic fixed-window tiers (explicit opt-in)

`TryAcquireAtomicFixedWindowTiersAsync` uses the already registered **named,
unwrapped `UseFixedWindow`** policies and their existing counter identities.
Every tier spends the same cost in one atomic provider operation, or none do.

```csharp
RateLimitTier[] tiers = [
    new("global", "all"),
    new("tenant", tenantId),
    new("user", userId)
];
RateLimitTierDecision decision = await limiter.TryAcquireAtomicFixedWindowTiersAsync(tiers, 1, cancellationToken);
```

All legs must resolve to distinct physical keys on one immediate counter
storage instance implementing `IAtomicCounterGroupLimitStorage`. The shipped
InMemory provider supports this within one process. The shipped Redis string
provider does not support it: same-slot and cross-slot requests are both
rejected before routing or mutation, never split into per-key calls. Mixed
routes and stores, buffered counters, decorators, composite or other
wrapped/mixed policies, concurrency permits and other algorithms are not
eligible. Local concurrency permits (#617) and mixed typed policies (#619)
are separate state owners and are never part of this counter transaction.
Policies, keys, cost, expiry, duplicate resolved keys and routing are
validated before any counter is changed. Invalid input or unsupported
configuration throws before charging; no sequential fallback is attempted.

The first oversized tier is returned after route validation. Otherwise a
known quota denial identifies the first rejecting tier without a retry
estimate, and an admission reports the last tier's remaining budget.
A known denial is a returned decision. A provider failure or uncertain
acknowledgment is indeterminate: it throws, may follow a committed write,
and must not be treated as a no-write denial or retried automatically.
The atomic path does not emit scalar per-tier acquire diagnostics. Ordinary
single-policy and `TryAcquireTiersAsync` calls keep their existing semantics,
including earlier debits if a later sequential tier is rejected.

---

## License

This project is licensed under the MIT License.
