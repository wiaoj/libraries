# Per-instance burst limits with one shared tenant quota

This executable integration example composes the existing local token bucket and Redis-backed fixed
window without changing either algorithm. Two independent .NET processes each start a Kestrel host on
an ephemeral loopback port. One disposable Redis container owns the shared quota.

## Run it

On Linux with the repository's .NET SDK and a local Docker daemon at `/var/run/docker.sock`:

```sh
project=tests/RateLimiting/Wiaoj.RateLimiting.Tests.RedisComposition/Wiaoj.RateLimiting.Tests.RedisComposition.csproj
dotnet build "$project" -c Release -p:GeneratePackageOnBuild=false
dotnet test --project "$project" -c Release --no-build --no-restore --filter-class Wiaoj.RateLimiting.Tests.RedisComposition.QuotaCompositionTests --minimum-expected-tests 5 --output Detailed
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

The algorithm clocks are frozen for determinism. The in-memory backend measures
expiry with its configured clock; real Redis has its own clock and a
millisecond TTL. The checks compare positive bounds, not identical durations between providers. Within Redis, a denial preserves the absolute expiration; within memory, the frozen-clock TTL remains unchanged. Fixed window and GCRA each run 50 gated pairs per provider. Losing requests do not overwrite the winning stored value.
Independent process-local concurrency permits are exercised by the existing
mixed-policy test and are not made distributed by Redis.

Redis is stopped deliberately at the end of the parity scenario to verify an
explicit unavailable decision for the three named algorithms. Pre-cancel is
injected before dispatch. The existing composition scenario separately models a
lost acknowledgement after an actual commit, not a real network failure. The
parity test checks explicit per-key reset and recovery after contention, not a concurrent reset; it does not claim Redis
reconnection or persistence across a restart. Docker startup/run failures are
test failures, not passing or skipped provider tests.

The matrix covers named algorithm state and key isolation. The existing mixed
fixed-window scenario covers typed tenant/user isolation and local permits;
equivalent typed nested/sibling and root-only contracts for all three
algorithms are still separate work under #590.
