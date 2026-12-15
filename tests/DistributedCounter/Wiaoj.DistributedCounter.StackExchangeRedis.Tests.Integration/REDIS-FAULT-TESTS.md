# DistributedCounter Redis fault tests

These integration tests use one disposable Redis server. Without an override, the
integration suite uses its Redis Testcontainer. To use an existing server, set
`WIAOJ_TEST_REDIS` to a dedicated, local test Redis connection string such as
`127.0.0.1:6379`. The fault tests with a relay require a single loopback endpoint.
Do not point this suite at a shared or production Redis instance.

```shell
dotnet test --project tests/DistributedCounter/Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration \
  --configuration Release -- --filter-class '*RedisCrossProcessRecoveryTests'
```

- **Healthy concurrent writes:** Three isolated DI providers, counters and
  multiplexers in one process write 10,000 increments to one Redis key. Their
  distinct flush boundaries exercise contention without relying on wall-clock
  timer ordering. An independent connection verifies the exact Redis sum. A
  zero-delta write with explicit expiration lets each node obtain its own
  acknowledged snapshot without changing the count. A cached read alone is not
  cross-node synchronization, and that update sets the Redis TTL again.
- **Confirmed non-dispatch:** Disconnect the test node and wait for the
  multiplexer to see the partition before calling flush. The buffered delta and
  its expiration remain pending; after reconnect, the same node applies the
  combined delta once, including a new increment captured during the outage.
- **Lost acknowledgement:** The relay withholds server replies while still
  forwarding requests. The independent connection observes the mutation before
  cutting the test node's socket. The node cannot know the outcome, so it
  quarantines the update rather than replaying it after reconnect. Explicit
  reconciliation uses a controlled, single-writer key; an application must
  coordinate other writers before overwriting a real counter.
- **Mixed outcomes:** `RedisCounterBatchOutcomeTests` independently covers a
  Redis batch with successful siblings and one overflow. Successful replies are
  retained and the error's outcome is unknown, not assumed non-applied.

## Three-process proof

`RedisCrossProcessRecoveryTests` launches three independent .NET processes,
each owning a distinct DI container, buffered counter, and Redis connection.
The parent verifies three different child PIDs and waits for all initial reads
before authorizing writes. Each child flushes at its own deterministic batch
boundaries; the test does not depend on background-timer ordering. The same
fixture relay isolates one child while the other two remain connected. The
parent independently confirms the exact persisted sum and both outage outcomes:
a known-unsent mutation is requeued, while a committed mutation with no returned
acknowledgement is quarantined. After the other writers stop at a barrier, the
faulted child explicitly reconciles from the observed value. All three
acknowledge the final Redis value before exiting with status zero.

## Distinct hosted flush cadences

`RedisHostedCadenceRecoveryTests` starts three separate DI providers, Redis
multiplexers and actual hosted auto-flushers in one process. Independently
controlled clocks drive the 1 s, 3 s and 5 s cadences; readiness is gated on
timer registration, then test-observed batch settlement gates assertions.
The test checks 10,000 buffered increments, continued writes through another
provider while one known-disconnected link is down, and exact recovery on the
first subsequent automatic tick after connectivity returns. No explicit
`FlushAllAsync` call or elapsed sleep decides whether a scheduled write passed.
Connection-state polling is bounded and belongs only to observing the real
connection state. A deliberate zero-delta update with explicit TTL lets a
lagging provider obtain its own acknowledgement and updated base value; an
idle tick does not constitute automatic synchronization.

### Remaining evidence for #28

The scheduled fixture is same-process; the separate three-PID fixture is
same-host with explicit flush boundaries. Neither proves actual multi-host
traffic, Redis Cluster/failover, or recovery of in-memory state after a crash.
A multi-host acceptance run needs three independently owned test runners across
actual hosts, dedicated Redis/links and permission to isolate one test link.
It must verify independent identities, retain a replayable event order and
clean up only fixture resources. It must distinguish a confirmed unsent delta
from an applied update with no acknowledgement. The latter stays quarantined
until explicit reconciliation with concurrent writers fenced; never blindly
resend it. Exactly-once and absolute throughput are not inferred.

## Performance coverage is separate

The [DistributedCounter benchmarks](../../../benchmarks/Wiaoj.Benchmarks.DistributedCounter/README.md)
cover alternate lookup, public batch reads, and comparable completed immediate
and buffered work with in-memory storage. This Redis process suite measures
correctness only. No sustained Redis or multi-host throughput, absolute
operations-per-second threshold, or allocation SLA is claimed by this suite.
