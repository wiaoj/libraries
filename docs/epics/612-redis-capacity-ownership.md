# 612: Redis capacity ownership is a no-go until a consumer needs it

**Decision: no-go.** Do not add a StackExchangeRedis capacity provider now. No
application in this repository consumes `ILoadBalancingCapacityProvider`; the
only implementations are test authorities. The existing contract is enough for
local and adapter pilots, and a Redis provider would add ownership, expiry and
fencing semantics that no current workload justifies. Numerical counter work
stays in #569.

## Required guarantees (specification, not an implementation)

A provider that reserves capacity in Redis would have to define all of these
before it could be trusted:

| Concern | Required guarantee |
| --- | --- |
| Atomic acquisition | One script or transaction checks the slot and writes the owner token; two callers cannot both receive the last slot. |
| Ownership-checked release | Release deletes only the reservation carrying the caller's token. A late release after expiry must not free a replacement owner's slot. |
| Renewal | A long operation can extend its lease while it is still alive, and a failed renewal is observable rather than silently ignored. |
| Expiry | A crashed owner's slot becomes available after a bounded time; the delay is an operational limit, not a promise that the old owner stopped working. |
| Ambiguous response | A timeout after the write may have committed. The caller must reconcile by token instead of assuming failure and retrying a second reservation. |
| Fencing | The protected destination must reject writes from an expired owner, for example with a monotonically increasing fencing token. A capacity lease alone cannot stop an already-running writer. |

## Prototype findings

**N/A: no Redis capacity provider or consumer exists, so there is nothing to
prototype against.** The reasoning below is the bounded behavior a prototype
would have to demonstrate:

- **Expiry during a long pause:** owner A expires while paused; B acquires the
  same slot; A resumes. A's release must be a no-op because its token is stale.
  A's write may still land unless the destination fences it. Do not promise a
  strict write cap in that case.
- **Recovery after disconnection:** the owner cannot know whether its last
  renewal committed. It must re-read the token before treating the lease as
  live, and the operation must tolerate an ambiguous outcome.
- **Late release after ownership changes:** release is compare-and-delete on
  the owner token, never an unconditional decrement.
- **Fencing:** only a destination that supports a fencing token or conditional
  write can reject a stale writer. LoadBalancing cannot provide that guarantee
  on behalf of an arbitrary backend.

## Operational limits

- Redis availability becomes part of the admission path; an outage must be an
  explicit refusal, not an optimistic grant.
- Expiry is not cancellation. A paused process can continue writing after its
  slot is reassigned.
- Clock skew and network delay affect renewal margins. Configure expiry well
  above the longest expected pause, and document the resulting recovery delay.
- Every pool and endpoint needs a stable identity that is not the DI key or a
  URL, and unrelated registrations must not share a slot accidentally.
- Cross-process capacity does not make the endpoint itself distributed: the
  destination still needs its own concurrency control and idempotency.

## Disposition

The contract and local providers remain as they are. Revisit only when a named
consumer needs cross-process capacity, can state its ambiguity and renewal
requirements, and controls a destination that can fence stale writers. Until
then, a Redis provider would be surface without evidence. Track numerical
counter semantics separately in #569.
