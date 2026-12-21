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

## Ownership and accounting

- **Circuit:** owns endpoint admission and recovery for its scope. The scope key
  contains the pool registration identity and the endpoint ID, so two pools with
  the same endpoint IDs have independent circuits.
- **Pool passive health:** still owns cooldown and latency. It receives the
  operation's real `EndpointObservation` exactly once through the ordinary lease.
- A circuit refusal is returned as `LoadBalancingResilienceRejection`. It is not
  turned into a backend failure, so one event cannot punish both layers.
- `GetStateAsync` is only a hint. `TryAcquireAsync` is always the final decision,
  which keeps a half-open recovery probe possible.
- Caller cancellation, quota refusal, capacity pressure, readiness exclusion and
  provider outage do not call `OnFailureAsync`. Only an explicit
  `EndpointObservation.BackendFailure` from the operation does.
- Every endpoint lease is released on completion, refusal, failure, cancellation
  and deadline expiry.

## Retry ownership and amplification

The adapter owns no retry loop. If the pool-level pipeline contains retry layers,
they are the only source of extra sends; the adapter never adds a second one. The
pipeline wraps the attempts, not one endpoint lease: a retry releases its endpoint
before backoff and the next attempt selects again. Pass one `IRetryBudget` instance
to every retry or hedge layer that protects the same dependency: the physical sends
are then bounded by the initial send plus the remaining allowance, not by the
product of each layer's maximum. The pilot measures six sends for five allowed
retries without a budget and two sends with one shared allowance.

Retry layers that do not share a budget still multiply. A pool-level pipeline and an
endpoint-level override can each contain retries, so give both the same
`IRetryBudget` instance when they protect the same dependency. Loops in the
application, the transport or a redirect handler run outside the bound pipeline and
cannot be observed or bounded here. Give them their own budget or remove them.

Reselection is best effort: a retried attempt does not add its endpoint to
`LoadBalancingContext.Excluded`, so the selector may choose the same endpoint again.

## Known boundary

The public `ICircuitBreaker` contract has no neutral probe release. A half-open
probe is claimed by `TryAcquireAsync` only when the adapter then dispatches
work, and that work's explicit outcome resolves it. A caller that cancels after
the probe is granted but during dispatched work leaves the probe to its
configured lease expiry; the adapter never claims a probe it does not dispatch.

A **pool-level** pipeline retry no longer spans the endpoint lease: the lease is
released before backoff and the next attempt reselects. An **endpoint-level**
pipeline override still runs inside that endpoint's attempt, so a retry there keeps
the lease across backoff. Move the retrying policy to the pool binding if that
matters; the remaining override design is tracked in #831.

An exception from the operation is not a backend observation. The adapter records
neither circuit nor passive health for it, and a claimed half-open probe is left to
its configured lease expiry. Only an explicit `EndpointObservation` is recorded.

If an inner layer such as a timeout cancels an attempt while its work is still
running, the adapter returns a deadline result instead of rethrowing the
cancellation, so an exception-only retry cannot acquire a second endpoint lease for
the same work. The detached work can still finish later and hold its lease until it
does; it is not reported as cancelled. A strategy that retries on the returned
result can still retry that deadline result and start a second attempt while the
detached first attempt holds its lease. The adapter cannot enforce non-retryability
across an opaque pipeline: prefer exception-only retry, or do not place a
result-retrying policy around a timeout.
