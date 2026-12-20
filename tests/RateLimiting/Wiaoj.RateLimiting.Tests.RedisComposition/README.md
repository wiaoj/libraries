# Per-instance burst limits with one shared tenant quota

This executable integration example composes the existing local token bucket and Redis-backed fixed
window without changing either algorithm. Two independent .NET processes each start a Kestrel host on
an ephemeral loopback port. One disposable Redis container owns the shared quota.

## Run it

On Linux with the repository's .NET SDK and a local Docker daemon at `/var/run/docker.sock`:

```sh
project=tests/RateLimiting/Wiaoj.RateLimiting.Tests.RedisComposition/Wiaoj.RateLimiting.Tests.RedisComposition.csproj
dotnet build "$project" -c Release -p:GeneratePackageOnBuild=false
dotnet test --project "$project" -c Release --no-build --no-restore --filter-class Wiaoj.RateLimiting.Tests.RedisComposition.QuotaCompositionTests --minimum-expected-tests 13 --output Detailed
```

This is an opt-in Docker suite, not part of the normal combined filter. Do not aim it at an existing
Redis deployment. The production application would use its existing authentication/authorization:
resolve the tenant from a verified principal or a server-side account mapping, never directly from
a caller's tenant header. The example's opaque ephemeral test credentials are not production auth;
the fixture-only control routes must not be copied into an application.

## How the example makes an admission decision

See [QuotaHost.cs](QuotaHost.cs) for the actual public DI registration and HTTP endpoint.
Both processes register the same named shared policy and Redis configuration. Their separate local
buckets use a freezeable clock in this test only. The fixed window is a shared counter with expiry:
it is simple and atomic for the example, not a promise of a strict rolling-window rate.

1. Evaluate the local per-instance, per-tenant token bucket first. Return **429** with a
   decision-derived `Retry-After` if denied; do not call shared storage.
2. If local admission succeeds, evaluate the shared tenant quota once. **429** from this step
   is a confirmed denial; it does not refund the local time-based permit. A refundable concurrency
   lease represents *in-flight capacity* and is not part of this example.
3. If storage is unavailable or the commit status is uncertain, fail closed with **503** and
   no fabricated `Retry-After`. The example has no automatic retry, local replacement quota, or
   fail-open branch. A lost response can follow a committed spend. These status codes are about
   admission, not exactly-once execution of any associated business operation.

The parent scenario checks independent PIDs, exact HTTP statuses/problem types, retry headers,
per-host dispatch attempt counts, and stored Redis values across three tenants. It injects a
known-before-dispatch timeout and deliberately hides a successful Redis operation result behind
a timeout after commit. The second models ambiguous acknowledgment to the HTTP caller; it does
not induce a real network partition or claim to characterize a network driver's reconnect behavior.
Readiness is signaled through a private child-process pipe. All assertions are ordered by explicit
responses and bounded deadlines; no throughput measurement or performance threshold is involved.

## Mixed policy across two hosts

`MixedPoliciesShareRedisAcrossProcessesAndKeepConcurrencyLocal` runs in a fresh
Redis 7.4 container with two independent processes. The test holds a real
`IConcurrencyPermit` on one host across requests. A local rejection leaves the
second shared fixed-window debit available to the other host. Both hosts then
observe exhaustion, while another tenant or user has its own balance.

For each of 50 fresh user keys, the two hosts compete for a single shared debit.
Exactly one request must succeed per key. The test then stops Redis and checks
that `FailClosed` releases the permit and `FailOpen` still evaluates a child
token bucket. This covers a stopped server with fail-fast client settings.
It does not simulate a network partition or test reconnection.


## Counter-backed provider parity

The same `CounterParityScenario` runs through two independent factories using
one shipped in-memory storage instance, and through two independent .NET
processes using one disposable Redis 7.4 container. The Redis fixture prints
the actual server version. Stored counter readbacks use the immediate strategy.

| Algorithm | Cross-provider contract checked | Authoritative representation |
|---|---|---|
| Fixed window | Oversized/canceled attempts do not spend, one full-cost winner, exact debit, denied retry cannot renew the expiry, per-key reset and recovery | Units in the active window |
| Weighted sliding window | Same matrix at a frozen rollover-aligned instant; the separate 50-pair weighted scenario also seeds the prior bucket | Current bucket units; previous bucket contributes a separate weighted estimate |
| GCRA | Same matrix, exact full-precision value after a competing CAS, confirmed denial is read-only | Theoretical arrival time as UTC ticks, not a request count |

Pinned provider versions: Redis image `redis:7.4-alpine`,
StackExchange.Redis 2.10.14, Testcontainers.Redis 4.14.0, and the
`Wiaoj.DistributedCounter` in-memory storage from this checkout.

The algorithm clocks are frozen for determinism. The in-memory backend measures
expiry with its configured clock; real Redis has its own clock and a
millisecond TTL. The checks compare positive bounds, not identical durations between providers. Within Redis, a denial preserves the absolute expiration; within memory, the frozen-clock TTL remains unchanged. Fixed window and GCRA each run 50 gated pairs per provider. Losing requests do not overwrite the winning stored value.
Independent process-local concurrency permits are exercised by the existing
mixed-policy test and are not made distributed by Redis.

A separate GCRA key proves time-based recovery without resetting or expiring the
stored theoretical arrival time. Both providers deny one tick before capacity
returns without renewing expiry. At the exact boundary two hosts compete for
the one recovered unit: one wins, the other sees the full retry interval, and
the shared record advances by precisely one interval. The per-request test
clock advances the algorithm only; Redis expiry remains on the server clock.

### Distributed burst and refill baseline (#585)

The same two processes compare existing Redis-backed GCRA with independent
process-local token buckets through the public limiter and an identical HTTP
fixture. Capacity is four, one unit returns after 15 logical seconds, and
three logical minutes of idle time recover the full burst. Over-capacity cost
is rejected. At initial burst, one-unit refill and idle recovery, exactly one
host can spend the available shared GCRA capacity; both local buckets can
spend. The shared GCRA record is checked after idle recovery.

The suite discards one workload per policy as warmup, alternates policy order,
and prints p50/p95 for 96 concurrent-pair HTTP request samples per policy.
These include loopback HTTP, host scheduling and serialization; they are
diagnostics rather than limits, an SLA, or a benchmark of a distributed token
bucket (there is no such implementation in this baseline). Both algorithm
clocks are explicitly controlled; the Redis expiry clock is not advanced.
This verifies idle refill, not Redis key expiration, clock skew, or a lost
response during the burst workload.

See [the fixture-only refill/spend proof and provider design](REDIS-BUCKET-PROVIDER-PROOF.md).

Redis is stopped deliberately to verify an explicit unavailable decision for
all three named algorithms. The same container is restarted and the original
two host clients must reconnect within a bounded readiness window. An existing
test-only loopback relay owns their unchanged endpoint while Docker may assign
the restarted Redis container a different upstream port. The relay does not
replace either client. They poll
only PING (never a quota debit). The first subsequent quota request is sent
once; the other host then sees its exact stored value and confirmed exhaustion.
This tests graceful stop/start in the disposable fixture, not durable recovery
of previously charged keys, a partition or replica failover. Pre-cancel is
injected before dispatch. The existing composition scenario models a lost
acknowledgement after actual commit, not a real network failure. Explicit
per-key reset is post-contention, not a concurrent reset. Docker failures are
test failures, not passes or skips.

The same providers and hosts also run a typed matrix for each of the three named
algorithms. A root-only rule charges one shared pool across tenants and hosts
while its occupied concurrency permit blocks only the owning host. A nested
tenant/user rule and an independent region sibling each own separate quota
state. The test holds a host-local user permit, proves other-host time admission,
checks exact refusing scope indices, then verifies that a sibling refusal
leaves the earlier nested charge intact. The same user in a different verified
tenant gets its own balance.

The typed matrix checks cross-host identity through observable admissions and
refusal scopes; the named matrix reads the actual stored counter and TTL.
The held-permit ordering is deterministic and is not a concurrent release/reset
race or a claim that Redis distributes the permits.

### Live Redis token bucket comparison (#585)

The same two .NET host processes compare the real Redis token-bucket adapter
against Redis-backed GCRA with capacity four and a one-day refill period.
Both paths accept the exact same full-cost requests over the same loopback
HTTP route. Each simultaneous pair must have one winner and one confirmed
denial, and an independent read verifies the stored debit. One burst per path
warms the code; alternating path order reduces systematic order effects.
The remaining 32 pairs per path report 64 HTTP samples (p50/p95), including
Kestrel, scheduling, and JSON. There is no pass threshold or production
throughput claim.

Separately, the test seeds two isolated adapter keys with depleted records
representing (1) one elapsed unit and (2) a fully idle bucket. Both processes
exercise the normal adapter and its real Redis TIME, not the logical proof's
test clock. The concurrent recovered unit/full burst is spent once and the
observed stored credit and expiry are checked. This controlled setup is not
a claim that an adapter state survives eviction or cluster failover.
