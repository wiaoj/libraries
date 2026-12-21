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

The adapter reserves a candidate under the normal eligibility and policy rules, then atomically asks its token bucket for one permit. On each denial it releases that lease without recording a backend failure. It can then consider another candidate from the original bounded snapshot, without revisiting a denied endpoint within that acquisition. An update can invalidate the snapshot rather than make the adapter chase new candidates. Buckets follow registration identity: an ordinary equal refresh keeps the budget, a genuine replacement gets a fresh budget, and unreachable registrations can be collected. The limiter sees an opaque key, not an endpoint ID, request value, or URL.

`NoEligibleEndpoint` means the selector could not provide a candidate, or the snapshot could not safely continue. `QuotaDenied` means quota denied one or more selected candidates and there were no more selectable candidates in that snapshot. If supplied, `RetryAfter` is the earliest positive advice from those denied buckets; it is not a guarantee and can change before the next call. A granted permit is spent even if the operation later fails, is canceled, or never uses the lease. Disposing a lease releases concurrency, not a token. There is no refund or implicit fallback in the HTTP adapter; the caller chooses how to translate either result.

## Separating capacity, quota, and HTTP

- A pool's `MaxInFlight` bounds held leases. A token bucket bounds admissions over time; it can reject even when the endpoint is idle. Neither option implements a distributed or per-tenant scheduler.
- Keep an acquired lease until the operation that owns it has completed, then dispose it. On caller cancellation, no lease transfers to the caller if acquisition did not return successfully. The adapter disposes any internal candidate lease it still owns. A token already spent by the limiter is not refunded.
- This adapter makes no HTTP requests. If the host elects to expose local 429/503, distinguish them from upstream statuses and use the HTTP helper only to interpret or format advice. An application deadline, retry, fallback, and non-idempotent replay decision stay outside the adapter.

The [real two-backend pilot](../README.md#two-owned-backends-opt-in-integration-recipe) demonstrates those three independent pieces: quota acquisition, explicitly scoped transport, and HTTP Retry-After interpretation.

This development adapter is outside the release train. The repository's local
package smoke checks consumption without publishing.

## Implementing a custom quota selector

Applications can substitute their own `IEndpointRateLimitedLoadBalancer<T>`.
Use the result factories rather than constructing an outcome and lease
independently:

- `EndpointQuotaResult<T>.Acquired(lease)` requires a non-null lease, with
  ownership transferred to the caller.
- `EndpointQuotaResult<T>.QuotaDenied()` reports quota rejection without
  advice; `QuotaDenied(retryAfter)` requires a positive advisory delay.
- `EndpointQuotaResult<T>.NoEligibleEndpoint()` reports no usable candidate.
  This is also the outcome of `default(EndpointQuotaResult<T>)`.

Register your implementation instead of the built-in quota adapter for the
same DI key. It should preserve the distinction between admission, quota
rejection, and missing routes and release any lease it does not transfer.

## Admission diagnostics

The DI-created adapter resolves the optional Core logger. Each `AcquireAsync`
call emits one source-generated Debug event 2107 with its final outcome,
selection-attempt and quota-denial counts, and whether retry advice is available.
The Core `Wiaoj.LoadBalancing` activity source also emits one Internal
`load_balancing.quota.acquire` span around the complete call, with individual
selection spans as children. Expected quota rejection and cancellation are not
Warning logs or Error spans. Unexpected faults set Error status without exporting
raw exception data. Count fields are trace/log values, not metric dimensions;
endpoint IDs, backend values, bucket keys and DI keys are never exported.

## Named logical quota before selection

Opt in by calling `ExecuteWithNamedRateLimitAsync` instead of the executor's
ordinary `ExecuteOnceAsync` on non-owning result values. Pass the already
registered `IRateLimiter`, a named policy, and an application-owned logical
quota key that does not change with the selected endpoint. One deadline
covers the named decision, selection and work. The policy is called once.
A refused policy returns its original `RateLimitRejection` (including
`StoreUnavailable` and any genuine retry advice) without selecting an endpoint.
If the deadline or caller cancellation wins while quota evaluation is still
in progress, a later grant cannot start selection. A confirmed debit is not
refunded when endpoint admission or actual work does not follow. Quota and work
callbacks must return their awaitables promptly. If the caller stops waiting,
the host must keep the rate provider and callback resources alive until the
operation settles.

This is a named, rate-only guard: it does not bind an endpoint quota, hold
workload permits, run a circuit, or retry. Registration-local endpoint quota
has its existing separate entry point.

## Named endpoint quota after authoritative capacity

To opt in to a single rate-only endpoint check, construct
`NamedEndpointRateLimitedExecutor<TEndpoint>` from the configured
`AsyncLoadBalancer<TEndpoint>`, an existing `IRateLimiter` and a named policy
dedicated to endpoint quotas. Do not reuse that named policy for arbitrary
logical keys. The key uses the selector's existing persistent authority
pool identity and the actual leased endpoint ID, never the DI key, URI,
caller payload or a copied policy key. Independent pools using the same
limiter must have distinct configured pool IDs even when their endpoints
use the same identifiers.

Capacity is acquired first. One unit is charged to the selected endpoint;
a refused quota returns its original reason, remaining allowance and retry
advice, attempts lease release exactly once and does not dispatch or select
again. A release error is recorded separately and does not replace that
refusal or assert that external capacity was returned. An
unclassified provider exception propagates after lease cleanup. If the
caller stops waiting during the quota check, a late grant releases rather
than starting work. Dispatched work keeps its lease until actual settlement.
Keep provider and callbacks alive for settlement; use non-owning results.
This endpoint-only call is not a permit, retry or HTTP adapter.


## Compose one logical and one endpoint quota

Call `ExecuteWithLogicalQuotaAsync` on the same executor with a distinct
logical policy and a trusted logical key. The order is logical quota,
authoritative capacity, leased endpoint quota, then actual work. Both policy
checks, selection and work share one deadline. Logical refusal never
selects; endpoint refusal never dispatches and attempts lease release before
reporting the refusal. A release error is recorded separately; it does not
confirm external capacity was returned. Each refusal retains its full
RateLimiting decision. Use distinct, dedicated policy names; custom limiter
registrations that alias those names to the same quota owner are not isolated.
The logical debit remains spent if endpoint capacity or quota later refuses.
Logical cost is explicit; endpoint cost stays one unit. No retry, reselect,
workload permit, circuit or HTTP transport is enabled by this call.

The retry overload of `ExecuteWithLogicalQuotaAsync` takes a
`LoadBalancingRetryPolicy`. The logical policy is still evaluated once for the
whole operation, while each replay-safe physical attempt acquires and releases
its own lease and charges its own endpoint bucket. The retry delay holds no
endpoint or pool capacity, and confirmed debits remain non-refundable.

## Bind policies to pool and endpoint builders

`UseRateLimiting` on a modular pool or endpoint builder binds an existing
RateLimiting policy to that exact registration. The callback receives the
parent identity (`ServiceKey`, and `EndpointId` for an endpoint callback), so
the caller never repeats the DI key or endpoint ID.

```csharp
services.AddWiaojRateLimiting(rate => {
    rate.AddPolicy("orders-logical", policy => policy.UseTokenBucket(100, TimeSpan.FromMinutes(1)));
    rate.AddPolicy("orders-endpoint", policy => policy.UseTokenBucket(10, TimeSpan.FromSeconds(10)));
});
services.AddLoadBalancing(lb => {
    lb.AddKeyedPool<Uri>("orders", pool => {
        pool.AddEndpoint("primary", primaryUri, endpoint =>
            endpoint.UseRateLimiting(limits => limits.UseEndpointPolicy("orders-endpoint")));
        pool.UseRateLimiting(limits => limits.UseLogicalPolicy("orders-logical"));
    });
});

var quota = provider.GetRequiredKeyedService<ILoadBalancingRateLimited<Uri>>("orders");
var result = await quota.AcquireAsync("tenant-42", new LoadBalancingContext(), cancellationToken);
using var lease = result.Lease;
```

- A **named** reference uses `IRateLimiter` and its registered policy name.
- A **typed** reference uses `IRequestLimiter<TRequest>` and a selector for the
  request: `UseLogicalPolicy<TRequest>(context => ...)` or
  `UseEndpointPolicy<TRequest>((endpoint, id) => ...)`. The RateLimiting package
  owns all `PartitionBy` and `When` evaluation; this adapter only invokes it.
- The logical policy runs once before selection. Its key is the explicit
  argument, or `LoadBalancingContext.SessionKey` when omitted; a named logical
  policy requires one of them. A logical refusal returns `LogicalDenied`
  without selecting an endpoint.
- The endpoint policy runs on each selected candidate. A refusal releases that
  lease, records no backend failure, and may select another candidate from the
  same bounded snapshot. A granted endpoint is returned with its lease.
- Endpoint keys combine the registration identity with the endpoint ID, so two
  pools that use the same endpoint IDs and policy name keep separate budgets.
- One reference per slot is allowed. A different reference for an already-bound
  slot throws before any service descriptor is added; repeating the same
  reference is a no-op.
- Charges are not refunded. A logical debit stays spent when endpoint admission,
  capacity or work later refuses. Endpoint debits spent on earlier candidates
  stay spent after a later refusal or reselection. A `StoreUnavailable` or other
  `RateLimitRejection` from RateLimiting is returned as a refusal, not converted
  into a backend failure. Concurrency permits are owned by the returned lease and
  are released when it is disposed.

Inline policy configuration through `IRateLimitPolicyBuilder` is a later
increment; this slice binds named and typed references only. The existing
registration-local token bucket methods remain separate and unchanged.

### Workload policies

`UseConcurrencyPolicy<TRequest>` binds the standalone
`IConcurrencyLimiter<TRequest>` registered by `AddConcurrencyPolicy`.
`UseWorkloadPolicy<TRequest>` binds the mixed `IRequestLimiter<TRequest>`
registered by `AddPolicy`. Both run once before endpoint selection and derive
their request from the trusted `LoadBalancingContext` through the supplied
selector. The RateLimiting package owns all `PartitionBy` and `When`
evaluation; this adapter only invokes the resolved limiter.

The returned lease owns the workload concurrency permit, together with any
logical and endpoint permits. A workload refusal returns `WorkloadDenied`
without selecting an endpoint. If logical admission or the endpoint quota later
refuses, the workload permit is released with the other permits, but a time
debit already committed by the mixed workload policy is not refunded. The
workload policy is never reacquired per endpoint attempt, so switching
endpoints or reselecting cannot bypass it. Endpoint-level workload callbacks
are rejected: workload admission belongs to the pool registration. The workload
methods are additive members of `ILoadBalancingRateLimitingBuilder`; a custom
implementation of that interface must implement them. `WorkloadDenied` was
appended to the outcome enum so the existing `EndpointDenied` ordinal is
unchanged.