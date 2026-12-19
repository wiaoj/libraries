# #573: Atomic increment receipts

Design candidate for [#573](https://github.com/wiaoj/libraries/issues/573) in epic #569. The Redis witness and private InMemory lane documented below do not expose a public product API.

## Contract to prove first

- One dedicated, explicitly owned counter route and one operation ID. Resolve the counter before dispatch. The identity is `(physical counter route, operation ID)`; the payload is the exact signed Int64 delta and the canonical initial expiry. Retention is fixed for a route version, not extended by retries.
- A new successful operation stores the balance and its receipt in one provider commit. Repeating the same ID and payload before the receipt deadline returns the original committed value tagged as a replay, not today's balance. Different payload for a live receipt returns a mismatch without mutation. Overflow or capacity rejection is definitive and writes no receipt.
- Use provider time and an exclusive deadline: when `now >= receiptDeadline` the operation ID has no deduplication guarantee and can be reused. A managed logical reset or expiry hides the value, not receipts; replay never recreates a deleted or expired value. Direct backend deletion is outside this contract.
- Transport loss or cancellation after enqueue is an unknown outcome, not a rejection. Never retry automatically. A caller may explicitly retry the same identity and payload only in its known retention window. After that bound, absence of a receipt is not proof the first operation never happened.

## Implementation boundary

The existing Redis scalar representation stores only the value. A second receipt key, a Wiaoj.Idempotency lease or an independently committed completion mark cannot atomically account for the debit and its replay result. The first test-only Redis witness uses one disposable fixture key containing a balance and bounded receipt map, with no on-disk version field. A version field is a proposed requirement for any persistent product format. Read Redis TIME once, prune expired receipts in the candidate state, validate exact arithmetic and all bounds, prebuild the response and commit with exactly one terminal SET. A physical key expires only after both the balance and the newest receipt are expired; a persistent balance retains its own key. On full capacity, reject new IDs without evicting unexpired receipts. The witness caps live receipts at four and the packed state at 16 KiB. It uses actual Redis TIME; production limits remain to be selected from measured workloads. Measure bytes per retained receipt, expired cleanup cost and latency before choosing production defaults.

Product wiring requires an explicitly owned route and collision guard like the grouped Redis namespace; the #651 guard is on this epic branch, but the Redis receipt lane is not wired in production. Do not expose an API under existing scalar Redis or invent an exactly-once guarantee: eviction, raw writes and Redis failover can invalidate receipts. The internal InMemory lane below reuses the exclusive publication boundary from #639–#641.

## First independent witness

Use the repo Redis Testcontainers fixture and a unique test-owned key, never the existing scalar or grouped writer. Exercise simultaneous duplicates from two clients and independent IDs, same ID with changed amount/expiry, commit observed from a second connection while the relay drops the first reply, retry before expiry, exact deadline/reuse, and a live receipt after logical value expiry. The first witness covers positive exact Int64 beyond 2^53, capacity preserving live receipts, and logical finite-balance expiry while a receipt is still live. Administrative reset, negative Int64 edges, malformed/overflow behavior, raw expiry preservation, benchmarks and failover remain follow-up. This witness does not change #570/#571 production routing or prove a public capability.

## Process-local InMemory lane

An internal opt-in lane uses the existing InMemory storage instance, not a
second provider or a public registration. One explicit policy specifies
positive retention up to one day and at most 256 receipt records across the
entire instance; fields are bounded to 256 physical key characters and 64 ASCII
operation-ID characters on this lane only. Ordinary counter key rules do not
change. Request identity is the resolved counter key and ordinal operation ID.
The exact Int64 delta and initial expiry are both payload, including when live
balance expiry is preserved.

InMemory uses a provider clock sample checked against the same exclusive
publication gate and write version used by a coherent snapshot. A concurrent
publication invalidates the sample; exhausting the bounded attempt count
returns contention without writing. A new balance and staged immutable
receipt state publish together under that gate. The receipt deadline starts
at the validated sample. A replay never extends it or modifies the balance.
Ordinary delete retains a live receipt, as does logical balance expiry.
Overflow, payload mismatch, capacity rejection and prepublication cancellation
do not publish a new balance or receipt.

An admitted new operation can remove expired receipt entries while staging;
there is no sweep or eviction of a live receipt. Each pass is bounded by the
configured limit, and idle expired records can remain physically present
within that limit until a later admission. No measured bytes-per-receipt,
latency, or durable delivery guarantee is claimed. Process termination,
disposal, eviction outside the lane, and Redis failover are outside the
InMemory guarantee. Retrying after the deadline may apply the amount again.
It uses the configured provider wall clock, not a monotonic elapsed-time
retention guarantee. A forward jump can shorten the effective window; a
backward jump can make an expired but unpruned receipt appear live again.
Pruned receipts cannot be recovered by clock changes.
The caller can discard a successfully committed response and retry the same
payload while its original receipt is live, but this is not an exactly-once
contract.

## Private Redis receipt lane candidate

The grouped key reservation guards a separate receipt subfamily:
`wiaoj:dc:grouped:v1:receipt:r1:<route>`. Colons are not accepted in ordinary
g1 group IDs, so even identical route labels cannot alias. The legacy scalar
route cannot open this lane. Existing raw/unmanaged writes are outside this
boundary. No binding, ACL configuration or migration is added.

One route is one counter. Its single packed state is
`r1:[1,retentionMs,capacity,false|[value,deadlineMs],["r",[id,delta,initialTtlMs,result,deadlineMs],...]]`.
Explicit immutable route policy is persisted; another handle with a different
policy is rejected while state exists. Signed Int64 values are canonical
decimal strings. The lane bounds encoded state to 16 KiB, receipt capacity to
1–64, retention to whole milliseconds up to one day, and ASCII route and
operation IDs to 64 characters. Initial finite balance TTL is whole milliseconds
up to 30 days. Persisted millisecond timestamps are bounded to 13 decimal
digits before Lua JSON encoding; the script rejects malformed shape,
duplicate IDs, incompatible version, overflow and wrong key type without
rewriting it.

One Redis primary command uses Redis TIME, stages the replacement, and has at
most one terminal mutation: a packed SET, or DEL only when a logical reset
leaves neither balance nor live receipts. Live balance TTL is preserved on
increment. Physical expiry is the latest balance/receipt deadline, or
persistent if the balance is persistent. A matching live receipt returns the
original result without SET, logical reset retains live receipts, and rejected
new IDs cannot evict live ones. Expired records are removed during admitted
updates and resets; no sweep or unbounded cleanup is needed. Redis TIME is
wall clock, so this is not a monotonic elapsed-time promise.

Cancellation before dispatch is known not dispatched. After dispatch a lost
acknowledgement or caller cancellation reports Unknown; the adapter does not
redirect, retry or fall back. The owned challenge confirms one dispatched
EVAL during a suppressed-response window using an independent command
counter. A new request using the identical operation ID and payload can replay
a retained result; this is not reconnect, crash, replication, or exactly-once
proof. Redis eviction, external deletion and server durability policy are
outside the lane. No latency or bytes-per-receipt measurements are claimed.
