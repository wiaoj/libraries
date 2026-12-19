# Resilience epic (#579)

Prove cross-process Redis behavior of existing circuit breakers and retry budgets before adding retry ownership and admission policy to the HTTP and LoadBalancing adapters. Keep existing defaults and public contracts unless a child issue explicitly adds an opt-in surface.

| Order | Work | Evidence required |
| --- | --- | --- |
| 1 | #591: shared Redis circuit and retry budgets | Distinct .NET processes, a disposable Redis instance, isolated keys, gated probe contention and rollback, and aggregate extra attempts through a Redis link outage and reconnect. Repeat races at least 50 times. |
| 2 | #592 and #595: HTTP retry budget and composed retry ownership | Loopback physical attempt counts cover quota exhaustion, cancellation, deadline, unsafe methods, response disposal and one retry owner across layers. |
| 3 | #593 and #594: optional LoadBalancing adapter and deadline outcomes | Keep adapter dependencies out of core. Exercise late completion and distinguish safely repeatable reads from writes with an unknown commit outcome. Coordinate with #583 and #568. |
| 4 | #596–#600: adaptive limits, operations, runtime policy updates, test helpers and diagnostics | Keep exploratory work separate from supported defaults. Require an evidence-backed recommendation before expanding runtime policy or public APIs. |

Child PRs target this epic branch. Only the umbrella PR targets main. Track the exact commit and CI run for each test; a draft is not acceptance evidence. No Redis Cluster failover or cross-machine runtime claim follows from two local processes and a single Redis container. No package publication is part of this epic.
