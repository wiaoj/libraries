# Rate limiting samples

The default mode illustrates basic policies. The optional tenant quota mode is a strict composition example, not a production service. Use a disposable Redis and bind both sample processes to loopback:

    docker run --rm -p 127.0.0.1:6389:6379 redis:7-alpine
    dotnet run --project samples/Wiaoj.Samples.RateLimiting --no-launch-profile -- --tenant-quota --urls http://127.0.0.1:5081 --TenantQuota:Redis=127.0.0.1:6389
    dotnet run --project samples/Wiaoj.Samples.RateLimiting --no-launch-profile -- --tenant-quota --urls http://127.0.0.1:5082 --TenantQuota:Redis=127.0.0.1:6389

Run each command in its own terminal. Send GET /api/tenant-quota to both ports.
The default identity, demo, comes from server configuration. For a separate demo tenant,
restart one process with --TenantQuota:DemoTenant=another. In an authenticated app,
resolve identity from authenticated, authorization-checked tenant state, not a
caller-supplied tenant-key header. This demo does not implement authentication.

Each process has its own 4-token bucket, replenished every five seconds. The shared
fixed-window limiter admits at most two requests per tenant per one-minute Redis window,
starting at the first successful spend. Both processes must point to the same Redis
and policy namespace to share counters.

| Status | Outcome | Accounting |
| --- | --- | --- |
| 200 | allowed | Both a local token and a shared permit were spent. |
| 429 | local-burst | No Redis lookup or call. |
| 429 | shared-quota | The spent local rate token is not refunded. |
| 503 | shared-quota-unavailable | Redis may be unavailable or the operation may already have spent a permit. Do not automatically repeat the quota operation or allow the request. |

Retry-After comes only from the denying decision when it supplies a delay.
Disposing a token-bucket lease does not refund a rate token. A refundable in-flight
capacity lease is separate and would need release on all completion paths.
The sample does not use a capacity lease, a local quota substitute, or fail-open.
Request cancellation after dispatch cannot undo an in-flight Redis command or refund
the already-spent local token.

The integration fixture uses two ASP.NET Core hosts, one disposable Redis, and a
controlled lost acknowledgement after an actual Redis write. It verifies shared quota,
tenant isolation, no Redis on local rejection, and the distinction between confirmed
denial and an unknown outcome.
