# #585: Redis refill-and-spend boundary

The [two-host HTTP baseline](https://github.com/wiaoj/libraries/actions/runs/50440836836/job/155636451569)
measured 96 requests per path on one hosted worker: Redis GCRA was 1.826 ms p50 /
2.738 ms p95, and separate local buckets were 0.575 ms p50 / 0.863 ms p95.
The latter are not globally coordinated and can admit two bursts; this is a
comparison of request paths, not Redis-only timing or a performance objective.

## Test-only proof

One key holds a versioned policy shape, remaining credit and the time of the last
spend. One unit costs one refill period in millisecond credits; each elapsed
millisecond restores capacity credits. Before multiplying, test whether the
elapsed time can fill the bucket, then saturate at its capacity. The proof
explicitly bounds the integer domain so calculations in Redis Lua stay exact.
The policy shape must match the stored shape. A shape change would require an
operator-owned migration decision, not an implicit return to full capacity.

Use provider TIME, not an application clock sampled by two hosts. Clamp small
backsteps at the stored timestamp and include the waiting gap in retry and
expiry. Reject a backstep beyond the explicit proof envelope. This does not
guarantee correctness across unbounded wall-clock jumps, topology failover or
key loss. A confirmed denial never changes the record or renews expiry. A
successful spend is one terminal SET with an expiry no earlier than when the
bucket is full again. Logical-time tests use a separate test-only script
prefix; the provider-clock race accepts no time argument. The logical-time
tests do not advance Redis expiry.

## Before any runtime API

The scalar DistributedCounter CAS can commit a replacement, but does not
sample provider time or perform the read/refill/spend in one operation.
Grouped counter limits under #571/#582 also do not expose this operation.
A narrow provider capability must own routing, clock and commit outcome.
Unsupported providers must be rejected explicitly; no silent local fallback.
Keep command bounds and policy key ownership in the provider seam, not in
an application-supplied script or clock.

Cancellation before dispatch can mean no spend. A timeout or cancellation
after dispatch cannot prove the spend was not committed. Treat it as
indeterminate, do not retry or debit locally, and do not fabricate retry
advice. The proof intentionally does not test dropped acknowledgements or
claim to transfer those guarantees from prior counter fixtures. Both fault
coverage and a stable provider capability are necessary before exposing an API.
