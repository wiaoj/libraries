# DistributedCounter Redis fault tests

These integration tests use one disposable Redis server. Without an override, the
integration suite uses its Redis Testcontainer. To use an existing server, set
`WIAOJ_TEST_REDIS` to a dedicated, local test Redis connection string such as
`127.0.0.1:6379`. The fault tests with a relay require a single loopback endpoint.
Do not point this suite at a shared or production Redis instance.

```shell
dotnet test --project tests/DistributedCounter/Wiaoj.DistributedCounter.Redis.Tests.Integration \
  --configuration Release --filter-class '*RedisCrossProcessRecoveryTests'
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

These tests do **not** prove exactly-once delivery, recovery of in-memory state
across a process crash, automatic drift convergence without a new acknowledged
write, or behavior under Redis Cluster or failover.

## Benchmark scope still open

`Wiaoj.Benchmarks.DistributedCounter` is already in the repository solution and
uses BenchmarkDotNet with a memory diagnoser. Its two existing benchmarks
compare one buffered increment and one immediate increment against in-memory
storage. The working-set recovery test is correctness evidence, not a throughput
test. The existing benchmark does not measure alternate CounterKey lookup,
the GetValuesAsync pooling path, or an independently sustained 100,000
operations/second workload. No allocation or throughput SLA is claimed here.
