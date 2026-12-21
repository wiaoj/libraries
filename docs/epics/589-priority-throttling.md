# #589: priority-aware throttling stays out of this package

**Decision: no-go for a priority scheduler in `Wiaoj.RateLimiting`.** Per-class
partitioned quotas and the bounded leaky-bucket queue already cover admission
and shaping. Priority classes, minimum service, and queue ordering belong to a
consumer-owned queue unless a measured workload proves otherwise.

## Trusted priority assignment

A priority value is security-relevant. It must come from authenticated,
authorization-checked server state or a host-owned classification, never from
an arbitrary client header, query parameter, or payload field. `Wiaoj.RateLimiting`
does not own request identity or authorization, so it cannot assign a trusted
class by itself. The adapter or application must pass a class derived from its
own trusted context.

## What exists today

| Capability | Existing shape | What it does not provide |
| --- | --- | --- |
| Per-class ceilings | Partitioned policies keyed by tenant, user, or another trusted value | A shared ceiling across classes |
| Per-class minimum service | A dedicated partition with its own bucket | A guarantee when the class has no traffic or is starved by another class |
| Waiting | Leaky-bucket queue, optionally bounded via `maxTrackedKeys` | Priority order, aging, or preemption |
| Cancellation | `CancellationToken` on acquisition and queue waits | A promise that a cancelled waiter frees capacity before its lease settles |
| Observability | Decisions, costs, partition events | Wait-time distributions or per-class starvation metrics |

A priority scheduler would add a new public queue surface, a class registry,
aging/minimum-service rules, and its own fairness and cancellation contract.
That is a larger change than a bounded quota rule.

## Comparison: reserved capacity vs weighted scheduling

Assume two classes, A (interactive) and B (batch), sharing one service with a
finite capacity, an overload of both classes, and bounded queues.

| Model | Strength | Failure mode | Assumption that must hold |
| --- | --- | --- | --- |
| Reserved capacity per class | Bounds A's wait and prevents starvation by construction | Wastes capacity when A is idle; B may be blocked below its share | Class shares are stable and the service can reserve capacity |
| Weighted scheduling | Uses idle capacity and can express relative shares | B can starve without aging or a minimum; A's latency rises with B's weight | Weights are trusted and the queue is bounded |
| Weighted scheduling + per-class minimum | Combines utilization with a starvation floor | More parameters and a harder admission/eviction proof | Every class has a credible minimum and queue bound |

Neither model creates capacity. Under sustained overload, a priority queue
only decides who waits and who is dropped. It can make the high-priority class
faster while increasing total wait and memory for everyone else. Without a
queue bound, a priority feature can turn backpressure into unbounded memory.

## Assumptions and reasoned result

The comparison assumes a trusted class source, one shared ceiling, positive
per-class minima, bounded queues, cooperative cancellation, and a service whose
capacity does not change with class. Under those assumptions:

- Reserved capacity is the safer first step for latency isolation, but it is
  not useful without a real multi-class consumer.
- Weighted scheduling is only defensible with aging or a minimum, otherwise
  low-priority starvation is a design outcome rather than an accident.
- The existing partitioned quotas already give independent ceilings without a
  scheduler. A queue is only needed when work can actually wait.
- No wait-distribution, dropped-work, or starvation measurement exists in this
  repository, so any claimed benefit would be hypothetical.

## Result

No executable comparison is claimed. There is no priority scheduler, no
trusted class source in the package, and no multi-class workload with measured
waits. The reasoned result is that priority scheduling is not justified inside
this package, and that a consumer-owned queue is the correct owner if shaping
is needed.

## Gate for a future go

Ship only with explicit opt-in and a demonstrated benefit on a real workload:
a trusted class source, one shared ceiling, explicit per-class minima, bounded
queues, cancellation, and metrics for wait distribution, dropped work, and
starvation. Compare reserved capacity and weighted scheduling against the
existing partitioned policy under identical overload, and keep the current
quota behavior unchanged when the scheduler is not enabled.
