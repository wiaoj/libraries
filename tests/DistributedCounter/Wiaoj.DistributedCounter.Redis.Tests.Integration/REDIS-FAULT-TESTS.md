# DistributedCounter Redis fault tests

These integration tests use one disposable Redis server. Without an override, the
integration suite uses its Redis Testcontainer. To use an existing server, set
`WIAOJ_TEST_REDIS` to a dedicated, local test Redis connection string such as
`127.0.0.1:6379`. The fault tests with a relay require a single loopback endpoint.
Do not point this suite at a shared or production Redis instance.

```shell
dotnet test --project tests/DistributedCounter/Wiaoj.DistributedCounter.Redis.Tests.Integration \
  --configuration Release -- --filter-class '*RedisBufferedCounterRecoveryTests'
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

These tests do **not** prove exactly-once delivery, recovery of in-memory state
across a process crash, automatic drift convergence without a new acknowledged
write, or behavior of separate application processes, Redis Cluster or failover.
They also do not add a latency, throughput or allocation SLA.
