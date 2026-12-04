# Endpoint quotas for Wiaoj.LoadBalancing

`Wiaoj.LoadBalancing.RateLimiting` is an optional in-process integration. It uses the pinned Wiaoj token bucket, with one immediately attempted permit per admitted operation and no queued wait for refill. It does not impose tenant or distributed quotas, instrument a transport, or change the default load balancer. It is not a replacement for a concurrency cap or passive health.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;

services.AddLoadBalancing(lb => {
    lb.AddPool(definitions, _ => new RoundRobinPolicy<Worker>());
    lb.AddEndpointRateLimiting<Worker>(capacity: 50, refillWindow: TimeSpan.FromSeconds(10));
});

// Resolve IEndpointRateLimitedLoadBalancer<Worker>, not the ordinary selector.
var result = await selector.AcquireAsync(default, cancellationToken);
if (result.Lease is { } lease) {
    using (lease)
        await OperateAsync(lease.Endpoint, cancellationToken);
}
// Without a lease, inspect result.Outcome and the optional result.RetryAfter.
```

Use `AddKeyedPool` followed by `AddKeyedEndpointRateLimiting` for the same exact DI key and resolve the keyed optional interface. There is no fallback to an unkeyed registration. Use a single quota selector per configured pool/DI key if callers must share its budget. Direct use of `ILoadBalancer<T>` intentionally does not spend a permit.

The adapter reserves a candidate under the normal eligibility and policy rules, then atomically asks its token bucket for one permit. On denial it releases that lease without reporting backend failure and tries a different candidate at most once within the original bounded snapshot. An update can invalidate the snapshot rather than make the adapter chase new candidates. Buckets follow registration identity: an ordinary equal refresh keeps the budget, a genuine replacement gets a fresh budget, and unreachable registrations can be collected. The limiter sees an opaque key, not an endpoint ID, request value, or URL.

`NoEligibleEndpoint` means the selector could not provide a candidate, or the snapshot could not safely continue. `QuotaDenied` means quota denied one or more selected candidates and there were no more selectable candidates in that snapshot. If supplied, `RetryAfter` is the earliest positive advice from those denied buckets; it is not a guarantee and can change before the next call. A granted permit is spent even if the operation later fails, is canceled, or never uses the lease. Disposing a lease releases concurrency, not a token. There is no refund or implicit fallback in the HTTP adapter; the caller chooses how to translate either result.
