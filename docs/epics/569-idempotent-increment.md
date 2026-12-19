# #573: Atomic increment receipts

Design candidate for [#573](https://github.com/wiaoj/libraries/issues/573) in epic #569. No provider capability or product API is enabled by this document.

## Contract to prove first

- One dedicated, explicitly owned counter route and one operation ID. Resolve the counter before dispatch. The identity is `(physical counter route, operation ID)`; the payload is the exact signed Int64 delta and the canonical initial expiry. Retention is fixed for a route version, not extended by retries.
- A new successful operation stores the balance and its receipt in one provider commit. Repeating the same ID and payload before the receipt deadline returns the original committed value tagged as a replay, not today's balance. Different payload for a live receipt returns a mismatch without mutation. Overflow or capacity rejection is definitive and writes no receipt.
- Use provider time and an exclusive deadline: when `now >= receiptDeadline` the operation ID has no deduplication guarantee and can be reused. A managed logical reset or expiry hides the value, not receipts; replay never recreates a deleted or expired value. Direct backend deletion is outside this contract.
- Transport loss or cancellation after enqueue is an unknown outcome, not a rejection. Never retry automatically. A caller may explicitly retry the same identity and payload only in its known retention window. After that bound, absence of a receipt is not proof the first operation never happened.

## Implementation boundary

The existing Redis scalar representation stores only the value. A second receipt key, a Wiaoj.Idempotency lease or an independently committed completion mark cannot atomically account for the debit and its replay result. An internal Redis feasibility test can use a disposable fixture key holding one versioned envelope with a balance and bounded receipts. Read Redis TIME once, prune expired receipts in the candidate state, validate exact arithmetic and all bounds, prebuild the response and commit with exactly one terminal SET. A physical key expires only after both the balance and the newest receipt are expired; a persistent balance retains its own key. On full capacity, reject new IDs without evicting unexpired receipts. The suggested initial proof bounds are 64 live receipts and 16 KiB packed bytes, with a fake-clock-free Redis integration test. Measure bytes per retained receipt, expired cleanup cost and latency before choosing production defaults.

Product wiring requires an explicitly owned route and collision guard like the grouped Redis namespace; that work is not currently on this epic branch (#651 merged into the RateLimiting epic branch). Do not expose an API under existing scalar Redis or invent an exactly-once guarantee: eviction, raw writes and Redis failover can invalidate receipts. Independently, InMemory promotion needs the publication boundary from #639–#641 or a separate supported representation, not a side receipt dictionary attached to concurrent scalar mutators.

## First independent witness

Use the repo Redis Testcontainers fixture and a unique test-owned key, never the existing scalar or grouped writer. Exercise simultaneous duplicates from two clients and independent IDs, same ID with changed amount/expiry, commit observed from a second connection while the relay drops the first reply, retry before expiry, exact deadline/reuse, and live receipt after value expiry/reset. Exercise positive and negative Int64 edges and prove malformed, overflow and capacity cases leave raw bytes and deadlines unchanged. Begin with this isolated witness; it does not change #570/#571 production routing or prove cluster/failover or a public capability.
