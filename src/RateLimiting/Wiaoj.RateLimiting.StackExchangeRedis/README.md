# Wiaoj.RateLimiting.StackExchangeRedis

An opt-in Redis token bucket. Service replicas use the same operator-owned
scope, policy name, partition key and Redis database. The host registers and
owns the singleton StackExchange.Redis IConnectionMultiplexer; the adapter
neither creates a second connection nor takes ownership of the existing one.

```csharp
services.AddWiaojRateLimiting(rate => rate.AddPolicy("upload", policy =>
    policy.UseStackExchangeRedisTokenBucket("production-catalog", 40, TimeSpan.FromSeconds(10))));
```

Register this with a top-level named AddPolicy only; default policies, composite tiers and typed policies are not supported. The stable Redis key uses a versioned digest of the scope, policy and
partition. The fixed-point bucket refills and spends in one primary execution
using Redis TIME; application clock differences do not influence the bucket.
The exact policy shape is checked against the existing record. Changing shape
while a record is live fails closed. Operators must own any quota migration
or scope change; a new scope starts with fresh capacity.

Only confirmed Redis grants are admitted. Oversized cost is rejected without
Redis; confirmed quota denial may include retry advice and does not write or
renew expiry. After submission, cancellation or loss of the response can
return StoreUnavailable; this is not proof that the debit failed. There is
no adapter retry, redirect resend or local substitute. A stale cluster route can fail closed. This policy cannot use generic
rate limit decorators: a fail-open deadline could grant while Redis still
owns an in-flight debit. A cancellation observed before submission throws.
Use a host-owned connection with bounded timeouts and preferably
BacklogPolicy.FailFast. Transport-specific reconnect/queue behavior is
not an exactly-once guarantee.

Capacity, whole-millisecond refill and their product are bounded to keep
Redis integer credit exact. Small backwards adjustments do not mint credit;
a larger detected time regression fails closed. Expiry, failover, eviction,
or deleting Redis data cannot protect state that is no longer present.
This package is excluded from the release train.

## Read-only headroom

A resolved named policy implements IRateLimitHeadroom. PeekAsync samples the
same Redis primary clock and projects whole units remaining and the time to
full refill, without creating keys, spending, or changing their deadline.
Redis 7 or later is required for the read-only script command. The Redis identity
needs EVAL_RO plus TIME, STRLEN and GET on the primary; unsupported servers or
permission denials fail explicitly and never fabricate an allowance. A concurrent
debit can make the snapshot stale immediately; it does not grant admission.
Missing or already expired state projects full capacity without persisting it.
Unverifiable state and unavailable Redis fail the observation rather than
reporting a fabricated full bucket or switching to a local quota. There is
no adapter retry.
