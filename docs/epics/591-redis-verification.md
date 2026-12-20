# 591: shared Redis circuit and retry budgets

Status in this environment: **N/A for execution**. Docker is not installed, so the
Redis Testcontainers fixture cannot start. The acceptance criteria are mapped below to
tests already in the tree; nothing was run here, and no test or production code was
changed.

## Acceptance mapping

| Criterion | Existing evidence |
| --- | --- |
| Two independent .NET processes, a disposable real Redis, shared policy keys, unrelated control keys | `RedisCircuitProcessTests.Independent_processes_share_probe_capacity_and_recover_after_composite_denial` and `RedisRetryBudgetProcessTests.Two_processes_share_extra_attempts_and_confirm_admission_again_after_link_reconnect` start two `RedisCounterChild` processes. `RedisTestFixture` starts `redis:7-alpine` unless `WIAOJ_TEST_REDIS` points at an existing server. Control keys: `acquire unrelated-control` and `run unrelated-control`. |
| Trip from one host, denial from the other, half-open contention, probe ceiling, rollback on composite denial, expiry, recovery | `RedisCircuitProcessTests` repeats 50 rounds across two processes; `RedisCircuitProcessWorker` asserts the composite denial and rollback; `RedisProbeOwnershipTests.Shared_backend_keeps_capacity_after_partial_composite_failures` checks the configured capacity and `Old_owner_cannot_release_replacement_in_the_same_redis_slot` checks lease ownership after simulated expiry. |
| Aggregate extra attempts against one shared retry budget, including outage and reconnect | `RedisRetryBudgetProcessTests` repeats 50 rounds, partitions and restores the relay, and covers a lost reply whose debit committed. `RedisRetryBudgetTests.Two_providers_share_atomic_retry_admission_without_charging_initial_requests` and `Disconnected_storage_cannot_authorize_a_retry_or_replace_the_operation_failure` cover atomic admission and disconnected storage. |
| Provider versions and repeated CI evidence | `RedisCircuitProcessTests` asserts the Redis server version is 7.x. Repeated CI evidence lives in CI artifacts, not in this repository. |
| Separate single-instance Redis from cluster failover | All of the above use one Redis instance. `docs/epics/579-resilience.md` states that no Redis Cluster failover claim follows from them. |

## Disposition

Not closeable from this environment alone. The code-level evidence exists, but the
issue's repeated CI evidence needs a run where Redis is available. No redesign.
