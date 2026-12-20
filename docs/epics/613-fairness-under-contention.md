# 613: fairness under contention stays a no-go for dynamic lending

**Decision: no-go for lending now.** Keep the existing shared pool ceiling and
per-registration limits. A lending policy is only worth designing after a
consumer shows sustained skew and a shared membership authority exists. Do not
promise an instantaneous equal share.

## Bounded reasoning model

Use a shared ceiling of nine slots across three replicas (A, B, C), three slots
each in the fixed split. Replica A has a sustained backlog; B and C arrive
later. Service is non-preemptive: an admitted operation keeps its slot until it
finishes.

| Policy | A admitted | B/C admitted while A is busy | Unused capacity when B/C have no demand | Maximum new-demand wait |
| --- | ---: | --- | --- | --- |
| Fixed 3/3/3 | 3 | Up to 3 each | 6 slots | Until one of B's or C's own slots frees, even if A is saturated |
| Unrestricted shared | 9 | 0 | 0 | Until A finishes an operation; sustained A traffic can starve B/C |
| Lending with a reserved floor | 9 while idle, reclaimed as A finishes | A reserved floor stays with B/C | 0 | Bounded by one A completion once reclaim starts, not by A's queue depth |

The table is a reasoning model, not a measured benchmark. It assumes one
process, equal service cost and a working membership view. The fixed split
protects latency but wastes capacity; unrestricted sharing maximizes throughput
but has no fairness guarantee; lending can keep both only if reclaim is
non-preemptive and a floor prevents the borrower from starving the owner.

## Identity and membership

- **Replica identity** is right for an autoscaling group: a joining replica adds
  demand, and a lost replica's share must be reclaimed rather than held forever.
- **Namespace or producer identity** is right when tenants or workloads must be
  isolated even while sharing a replica. A replica is not a tenant boundary.
- Membership needs a lease with expiry and an owner token. A participant that
  pauses must not keep a share indefinitely, and a late release must not free a
  replacement's share. The same stale-owner problem appears in #612.
- Autoscaling changes the divisor. A policy must react to membership changes
  without revoking active writes or oscillating on every heartbeat.

## Starvation and reclaim risks

- Lending without a reserved floor lets one backlog consume the ceiling and
  starve late arrivals.
- Strict priority or first-come reclaim can starve the borrower when the owner
  wakes up.
- Preempting active work would duplicate or corrupt writes; reclaim must wait
  for completion.
- A lost participant can hold a share unless expiry and ownership checks are
  explicit.
- Fair-share metrics can look good while a single workload waits forever; track
  maximum wait per identity, not only average utilization.

Measure wait time for new demand, completed throughput, unused capacity and the
maximum per-identity wait across skewed arrivals. Repeat with a member join,
member loss and a paused member. A policy that only improves average
throughput while increasing the worst-case wait is not a fairness improvement.

## Decision

No lending implementation and no new product code now. The existing local
ceiling remains the admission authority. If a consumer demonstrates sustained
skew, implement lending as a separate opt-in policy with:

- a reserved floor per identity,
- non-preemptive reclaim after work settles,
- lease-based membership with owner tokens,
- explicit metrics for worst-case wait and unused capacity,
- a documented boundary for stale participants.

That is a later design with its own evidence. It should not change the core
lease contract or promise instantaneous equal shares.
