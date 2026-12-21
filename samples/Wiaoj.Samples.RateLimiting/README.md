# Rate limiting samples

## Request policies

Run the console consumer with local counter storage. No server is required.

```powershell
dotnet run --project samples/Wiaoj.Samples.RateLimiting -c Release --no-launch-profile -- --request-policy
```

`AddPolicy<Upload>(p => p.MaxConcurrency(1))` and `AddPolicy<Upload>().MaxConcurrency(1)` are alternative ways to register the same default policy. Resolve it with
`GetRequiredService<IRequestLimiter<Upload>>()`.
The call `UsePolicy("total")` inside it selects the separate algorithm registered
with `AddPolicy("total", ...)`.

`RequestPolicySample.cs` combines a root fixed window and concurrent limit, a
tenant sliding window with two slots per tenant, and a user token bucket with one slot per tenant/user pair.
While A/1 owns a permit, a second A/1 stops before spending quota. B/1 can
proceed. Disposing the first permit frees the slot but does not restore tokens.

```text
ConcurrencyLimitReached at scope 2
Accepted B/1
QuotaExceeded at scope 2
```

The root treats a timeout as `StoreUnavailable` and never retries a possible
debit. The tenant policy propagates exceptions. Use `--concurrency` for permits
alone and `--partitions` for time quotas alone.

## Typed concurrency

Run the console consumer without a server or external store. The sample holds
a bootstrap permit for A/1. A bootstrap request for B/1 hits the shared
bootstrap limit. A normal A/1 hits the catalog/locale limit. Ordinary A/2
and B/1 proceed. Disposal releases all four slots and A/1 can bootstrap again.
The sample uses 8 policy-wide, 2 per namespace, 1 per catalog/locale and
1 shared bootstrap permit within one process.

```powershell
dotnet run --project samples/Wiaoj.Samples.RateLimiting -c Release --no-launch-profile -- --concurrency
$env:DOTNET_TieredCompilation = "0"
dotnet samples/Wiaoj.Samples.RateLimiting/bin/Release/net11.0/Wiaoj.Samples.RateLimiting.dll --measure-concurrency
```

Three Windows x64 .NET 11 Release processes produced the following results
with tiered compilation disabled. Each measurement uses 20,000 warmup calls
and 100,000 successful acquire/dispose cycles on one thread with the same request.

| Path | Median ns/op | Allocated bytes/op |
| --- | ---: | ---: |
| LocalConcurrencyLimiter, string key | 64 | 32 |
| Typed policy-wide limit | 114 | 32 |
| Typed string partition | 346 | 184 |
| Atomic root + namespace + (catalog, locale) + false bootstrap condition | 789 | 448 |

The two single-limit paths reuse the original local lease. The nested path
includes resolving keys and releasing one composite permit. These figures
exclude startup and contention and are specific to this machine.

## Typed partitions

Run the local consumer from the repository root. It prints True, False, True
for user 1 in tenants A, A, B. This mode needs no server or external storage.

```powershell
dotnet run --project samples/Wiaoj.Samples.RateLimiting -c Release --no-launch-profile -- --partitions
$env:DOTNET_TieredCompilation = "0"
dotnet samples/Wiaoj.Samples.RateLimiting/bin/Release/net11.0/Wiaoj.Samples.RateLimiting.dll --measure-partitions
```

The measurement mode uses a frozen clock, one thread, 20,000 warmup calls and
100,000 measured successful calls per depth with integer selectors. Medians
from seven Release processes on Windows x64, .NET 11, Ryzen 5 7500F follow.
Timings move by roughly ten percent between runs; allocation counts are exact.

| Levels below root | ns/call | Additional ns | Allocated B/call |
| --- | ---: | ---: | ---: |
| 0 | 153 | — | 0 |
| 1 | 557 | 404 | 152 |
| 2 | 892 | 335 | 304 |
| 3 | 1,231 | 339 | 456 |

Selectors now write their value directly into the digest frame instead of
boxing it, and the token-bucket path resolves keys into bounded stack storage.
Before that change the same probe allocated 216, 400 and 584 B/call at depths
1-3 and measured 545, 919 and 1,237 ns/call. The remaining allocation is the
64-character hexadecimal key retained per level. Timings stayed within
run-to-run variance because SHA-256 and hex conversion dominate the call.

The churn probe submitted 32,768 distinct device paths with caps of 16 tenants,
512 users and 4,096 devices. It admitted 4,096 and allocated 15,739,464 bytes.
At peak occupancy the managed heap grew by about 1,260,968 bytes. After advancing
one full window, pruning all 4,624 entries took 1.2 to 3.0 ms across runs and the
heap remained about 262,184 bytes above baseline, including reusable dictionary
storage. These are local smoke measurements. Heap deltas use forced collections
and include process noise. They do not measure peak RSS or contention.

A non-consuming headroom read was measured for every local algorithm that
exposes `IRateLimitHeadroom`, using the in-memory counter provider, one thread,
20,000 warmup reads and 100,000 measured reads. The harness prints one value per
process; the values below are medians taken across ten manual Release runs, and
allocated bytes were identical in every run. The clock stays frozen, only one
warmed key is read, and allocation is per-thread
(`GC.GetAllocatedBytesForCurrentThread`), so continuations that run on another
thread are not attributed to the read.

| Algorithm | ns/read | B/read |
| --- | ---: | ---: |
| Token bucket | 73 | 0 |
| Weighted sliding window | 467 | 544 |
| Exact sliding log | 75 | 0 |
| GCRA | 205 | 184 |

Timing varies between runs. The counter-backed sliding window and GCRA allocate
on every read; the token bucket and sliding log do not. The Redis token bucket
is **N/A** here: it needs a live Redis primary, and its read cost is measured by
the Redis composition test when that suite runs. The RateLimiting README lists
which algorithms support a reading and which are deliberately unsupported. A
reading is a snapshot and never grants admission.

## Redis tenant quota

The default mode illustrates basic policies. The optional tenant quota mode is a strict composition example, not a production service. Use a disposable Redis and bind both sample processes to loopback:

    docker run --rm -p 127.0.0.1:6389:6379 redis:7-alpine
    dotnet run --project samples/Wiaoj.Samples.RateLimiting --no-launch-profile -- --tenant-quota --urls http://127.0.0.1:5081 --TenantQuota:Redis=127.0.0.1:6389
    dotnet run --project samples/Wiaoj.Samples.RateLimiting --no-launch-profile -- --tenant-quota --urls http://127.0.0.1:5082 --TenantQuota:Redis=127.0.0.1:6389

Run each command in its own terminal. Send GET /api/tenant-quota to both ports.
The default identity, demo, comes from server configuration. For a separate demo tenant,
restart one process with --TenantQuota:DemoTenant=another. In an authenticated app,
resolve identity from authenticated, authorization-checked tenant state, not a
caller-supplied tenant-key header. This demo does not implement authentication.

Each process has its own 4-token bucket, replenished every five seconds. The shared
fixed-window limiter admits at most two requests per tenant per one-minute Redis window,
starting at the first successful spend. Both processes must point to the same Redis
and policy namespace to share counters.

| Status | Outcome | Accounting |
| --- | --- | --- |
| 200 | allowed | Both a local token and a shared permit were spent. |
| 429 | local-burst | No Redis lookup or call. |
| 429 | shared-quota | The spent local rate token is not refunded. |
| 503 | shared-quota-unavailable | Redis may be unavailable or the operation may already have spent a permit. Do not automatically repeat the quota operation or allow the request. |

Retry-After comes only from the denying decision when it supplies a delay.
Disposing a token-bucket lease does not refund a rate token. A refundable in-flight
capacity lease is separate and would need release on all completion paths.
The sample does not use a capacity lease, a local quota substitute, or fail-open.
Request cancellation after dispatch cannot undo an in-flight Redis command or refund
the already-spent local token.

The integration fixture uses two ASP.NET Core hosts, one disposable Redis, and a
controlled lost acknowledgement after an actual Redis write. It verifies shared quota,
tenant isolation, no Redis on local rejection, and the distinction between confirmed
denial and an unknown outcome.


## Bounded local sliding-window log

Opt into a per-policy limit on retained identity logs:

```csharp
services.AddWiaojRateLimiting(rate => rate.AddPolicy("upload", policy =>
    policy.UseSlidingWindowLog(limit: 10, window: TimeSpan.FromMinutes(1), maxTrackedKeys: 4096)));
```

Use an application-resolved identity, not a caller-selected cardinality
source. The bound applies to tracked identities, not request cost. Existing
identities keep their exact rolling quotas even when the policy is full. A
fresh identity receives `PartitionLimitReached` (without a promised retry
time); no live identity is evicted to let it in. The existing periodic
sweeper makes slots available after every timestamp in an idle log falls
strictly outside the rolling window. Pruning is batched, so even after expiry a slot remains unavailable until a
later sweep reaches that log. No window lengths or quotas are
shortened to reclaim capacity.

`rate_limit.partition.events` reports `saturated` and `pruned` with the
policy name and without per-identity tags. This opt-in does not change
the existing generic acquire tracing contract. Existing two-argument
`UseSlidingWindowLog` registrations remain unbounded by key count.
No other algorithm, queue or distributed counter is changed.

The same log also supports non-consuming inspection:

```csharp
if (limiter.GetPolicy("upload") is IRateLimitHeadroom headroom) {
    RateLimitHeadroom snapshot = await headroom.PeekAsync(uploadIdentity, cancellationToken);
    // Render the observation; it does not reserve or grant the next acquisition.
}
```

Remaining headroom subtracts only the live timestamp costs. The reset
estimate is the next time an existing debit stops counting, including
the rolling window's inclusive cutoff. A cold key blocked by the tracking
bound reports zero remaining with no reset estimate (`TimeSpan.Zero`):
the reader cannot predict when a sweep will reach an idle log. Peeking
does not add keys, purge expired entries, or emit decisions or spend
metrics. Inspecting a known identity scans its retained log under the
same entry lock; readings can be stale immediately under contention.
