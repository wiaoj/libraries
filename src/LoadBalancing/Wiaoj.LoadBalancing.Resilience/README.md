# Resilience policies for Wiaoj.LoadBalancing

`Wiaoj.LoadBalancing.Resilience` is an optional, development-only adapter. It binds
Resilience policy references to one LoadBalancing pool or endpoint registration. It
does not replace `Wiaoj.Resilience`, change the default selector, or add a transport.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Resilience;

services.AddWiaojResilience(resilience =>
    resilience.AddConsecutiveBreaker<PaymentsCircuit>(options => {
        options.FailureThreshold = 5;
        options.BreakDuration = TimeSpan.FromSeconds(30);
    }));

services.AddLoadBalancing(lb =>
{
    lb.AddKeyedPool<Uri>("payments", pool => {
        pool.AddEndpoint("primary", new Uri("https://pay-a.example"), endpoint =>
            endpoint.UseResilience(resilience => resilience.UseCircuitBreaker<PaymentsCircuit>()));
        pool.UseResilience(resilience => resilience.UsePipeline("payments-write"));
    });
});

var executor = provider.GetRequiredKeyedService<
    ILoadBalancingResilientExecutor<Uri>>("payments");
```

## What this slice implements

- Named and strongly-typed references to `IResiliencePipeline` for the work
  around one dispatched operation.
- Named and strongly-typed references to `ICircuitBreaker` for endpoint
  admission and outcome reporting.
- Pool-level bindings with per-endpoint overrides under the same exact DI key.

Inline composition through `IResiliencePipelineBuilder` is deferred. The adapter
never adds automatic retries, fallback writes, hedging or coalescing of its own.
A bound pipeline may contain those layers; for a non-idempotent write, bind a
pipeline that does not retry or hedge.

## Retry budget and fallback

A retry budget is reused by binding a pipeline whose retrying strategy was
configured with `IRetryBudget`. The adapter owns no retry loop, so it adds no budget
hook of its own and cannot charge a retry it does not perform.

A fallback is a terminal application policy. The adapter returns a typed execution
or circuit-refusal result, and the caller decides whether to apply a fallback to it;
the adapter does not call `ExecuteWithFallbackAsync`. Inline `UseRetryBudget` or
`UseFallback` builder methods are therefore N/A until a consumer needs them, rather
than new public API without one.

## Ownership and accounting

- **Circuit:** owns endpoint admission and recovery for its scope. The scope key
  contains the pool registration identity and the endpoint ID, so two pools with
  the same endpoint IDs have independent circuits.
- **Circuit scope is not an authorization boundary.** It is a DI registration
  identity: anyone who can resolve the same keyed pool services shares the scope,
  so it must not be used to separate untrusted tenants.
- **Pool passive health:** still owns cooldown and latency. Each attempt's real
  `EndpointObservation` is recorded exactly once through that attempt's lease.
- A circuit refusal is returned as `LoadBalancingResilienceRejection`. It is not
  turned into a backend failure, so one event cannot punish both layers.
- `GetStateAsync` is only a hint. `TryAcquireAsync` is always the final decision,
  which keeps a half-open recovery probe possible.
- Caller cancellation, quota refusal, capacity pressure, readiness exclusion and
  provider outage do not call `OnFailureAsync`. Only an explicit
  `EndpointObservation.BackendFailure` from the operation does.
- Each attempt's endpoint lease is released when that attempt settles, before any
  pipeline backoff. A detached attempt keeps its lease until its work actually
  settles, even after the deadline has already returned to the caller.
- A settled attempt (`CircuitAttemptSettledException`) is neutral: it is neither a
  retryable result nor a circuit failure.

## Retry ownership and amplification

The adapter owns no retry loop. A bound pipeline's retry layers are the only source
of extra sends; the adapter never adds a second one. The pipeline wraps the
attempts, not one endpoint lease: a retry releases its endpoint before backoff, and
the next attempt selects again with the tried endpoints in
`LoadBalancingContext.Excluded`. Pass one `IRetryBudget` instance to every retry or
hedge layer that protects the same dependency: the physical sends are then bounded
by the initial send plus the remaining allowance, not by the product of each layer's
maximum. The adapter unit test measures six sends for five allowed retries without a
budget and three with an allowance of two; the pilot measures two real sends with an
allowance of one.

Retry layers that do not share a budget still multiply. One executor runs one bound
pipeline (the pool binding or an endpoint override, never both), but another
executor, an outer retry or a hedge can still retry the same dependency: give them
the same `IRetryBudget` instance. Loops in the application, the transport or a
redirect handler run outside the bound pipeline and cannot be observed or bounded
here. Give them their own budget or remove them.

Attempts are sequential. A bound pipeline that invokes its callback concurrently
(a hedge-like custom pipeline) is rejected with an `InvalidOperationException`
rather than racing the exclusion set or holding two endpoint leases.

## Known boundary

A half-open probe claimed by the adapter is returned when the attempt settles
without using it, including a cancellation the work observed or an unclassified
exception. Expiry still
applies when the breaker does not support revertible admission (a custom breaker or
`ManuallyControlledCircuitBreaker`; see `CircuitProbeLease.HasReservation`) or when
dispatched work never settles. The adapter never claims a probe it does not dispatch,
and it never releases a probe while its work is still running.

Both pool-level and endpoint-override retries wrap the attempts outside the lease,
so a retry does not hold capacity during backoff. An endpoint override is resolved
from a preview (no reservation) or from a probe lease that is returned immediately.
The first attempt is pinned to that endpoint, so the pipeline key, the circuit scope
and the passive-health accounting describe the same endpoint. A pool with no endpoint
override skips the probe.

An endpoint override is a logical-operation policy anchored at the first endpoint:
later attempts may run on other endpoints, and the pipeline key stays the first
endpoint's key. Pin only the first attempt, because pinning every attempt would
defeat reselection.

The probe lease is returned before the pinned attempt. If the pinned endpoint becomes
saturated in that window, the attempt is denied while the other endpoints are
excluded. Reserving the probe for the attempt needs a pre-acquired-lease contract in
the core executor.

An exception from the operation is not a backend observation. The adapter records
neither circuit nor passive health for it, and a claimed half-open probe is left to
its configured lease expiry. Only an explicit `EndpointObservation` is recorded.
The exception is unclassified: it may be caller cancellation, a local bug or a
backend fault, and the transport layer already owns status classification.

If an inner layer such as a timeout cancels an attempt while its work is still
running, the adapter throws `CircuitAttemptSettledException`, an
`ArgumentException` subclass that the built-in retry strategies never retry, and the
caller receives a deadline result. The detached work can still finish later and hold
its lease until it does; it is not reported as cancelled. A custom pipeline that
catches and retries every exception can still retry it.
