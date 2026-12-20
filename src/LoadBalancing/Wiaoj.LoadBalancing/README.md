# Wiaoj.LoadBalancing

An in-process .NET 11 selector for application-owned backends. It combines
an endpoint pool, policies, lease accounting, and optional DI registration.

```csharp
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Policies;

EndpointPool<string> pool = new(
[
    new(EndpointId.From("first"), "worker-a") { MaxInFlight = 4 },
    new(EndpointId.From("second"), "worker-b") { MaxInFlight = 4 }
]);
ILoadBalancerDiagnostics<string> selector =
    new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());

if (selector.TryAcquire(default, out var lease, out var decision))
{
    using (lease)
        Console.WriteLine(lease.Endpoint);
}
else
{
    Console.WriteLine(decision.Reason);
}
```

A lease counts owned in-flight work, not requests per second. Keep it through
the operation, including on cancellation when the underlying work has not yet
settled. Configure readiness, warm-up, and passive health explicitly. Core
does not start timers, contact backends, or retry operations itself.

For explicit DI registration, the fluent root returns an `ILoadBalancingBuilder`;
the callback root returns the original `IServiceCollection`.

```csharp
services.AddLoadBalancing()
    .AddKeyedPool<string>("catalog")
    .AddEndpoint("first", "worker-a", _ => { })
    .UseRoundRobin();
```

Calling either root without configuring a pool does not register a default
selector. Pool and endpoint registration retain the existing key and lifetime rules.

An optional `EndpointPoolOptions.MaxInFlight` caps simultaneous leases across
all selectors on one pool. `DefaultEndpointMaxInFlight` supplies a local
endpoint default; an explicit `EndpointDefinition<T>.MaxInFlight` takes
precedence for that endpoint. For example, a pool of 60 with an endpoint
default of 30 and a primary override of 40 can grant 40 on primary and at most
20 on secondary while those leases are held. Rejections do not reserve either
counter. The counters are process-local; separately registered pools and
separate hosts do not share them. An outstanding lease counts against the
pool until released, even when its endpoint is replaced. A canceled drain
wait does not release the operation's lease.

Existing configurations remain endpoint-only unless a pool ceiling is
selected. The additional aggregate gate and counter are allocated only for
a configured pool; there are no new per-lease allocations or network calls
in the unconfigured path. This source change is not a throughput benchmark.

### Required external capacity

Set `RequireExternalCapacity` on the pool and explicitly construct an
`AsyncLoadBalancer<T>` over that exact pool, policy, stable pool ID and
authority. Ordinary selectors referencing the protected pool refuse
before ranking; unrelated pools, including different DI keys, are unchanged.
The application owns and configures the authority for the lifetime of the
selector. There is no fallback provider, transport wiring, or async DI
registration convention in this slice.

```csharp
var pool = new EndpointPool<Uri>(endpoints, new EndpointPoolOptions
{
    RequireExternalCapacity = true,
    MaxInFlight = 16
});
IAsyncLoadBalancer<Uri> selector = new AsyncLoadBalancer<Uri>(
    pool, new RoundRobinPolicy<Uri>(), new LoadBalancingPoolId("payments"), capacityProvider);
var admission = await selector.AcquireAsync(context, attemptId, cancellationToken);
if (admission is EndpointLeaseGranted<Uri> grant)
{
    await using (var lease = grant.Lease)
    {
        await SendAndConsumeResponseAsync(lease.Endpoint, cancellationToken);
    }
}
```

`EndpointLeaseResult<TEndpoint>` is a C# 15 union. A `EndpointLeaseRejected` case
carries only its refusal reason: `Busy`, `NoEligibleEndpoint` or
`Unavailable`. It never holds a lease. Caller cancellation is reported separately.
A default/empty union is an invalid selector result, not a grant or a refusal.

Pending calls hold provisional local capacity, but do not hold the pool lock
across the provider call. A grant only transfers after checking the selected
registration and its eligibility generation. This is the admission boundary;
subsequent drain allows already transferred leases to finish. Only a provider's
endpoint-local busy result can try another candidate. A pool-wide busy or
unavailable result stops selection. Cancellation that arrives while a provider
is running waits for its outcome so a late grant can be released without
starting the operation. Dispose the returned lease after the actual physical
work settles. The lease releases external capacity first and always releases
its local slot when that disposal finishes, even if it fails. A remote
release failure is not proof the remote slot was reclaimed. On a transferred
lease, disposal reports the error to its owner. If a pending grant must instead
be discarded, the original cancellation or denial is preserved; a release fault
is reported separately through the warning and
`wiaoj.load_balancing.capacity.cleanup_failures` metric with phase
`untransferred`. Provider reservation disposal must not wait for the same
admission or joint lease whose release is in progress.

### Single-operation execution

`LoadBalancingExecutor<T>.ExecuteOnceAsync` is an opt-in orchestration seam
above `IAsyncLoadBalancer<T>`. It tries one admission and invokes at most one
work delegate within the same deadline. No work is scheduled on denial or
after an admission that returns past the deadline.

The delegate returns `LoadBalancingWorkResult<TResult>` and can explicitly
classify a real backend response or failure. An exception alone does not mark
a backend unhealthy. If the caller stops waiting, the physical operation's
owner still observes the eventual result and disposes its lease. The caller's
cancellation reports its original token; an expired deadline returns
`DeadlineExceeded`. If work and then cleanup fail, the work exception wins.
A late detached failure is observed and counted in
`wiaoj.load_balancing.execution.faults` without logging request identifiers.

The selector and operation must return their awaitables promptly; their
synchronous prefixes cannot be preempted. The operation completes it only
after physical work settles. Use `ExecuteOnceAsync` for non-owning values or
`ExecuteOwnedOnceAsync` with an explicit cleanup callback for owned results.
The callback runs once for a completed value not transferred to the waiter,
including if lease release fails. A cleanup fault does not change the primary
result and is counted separately. Cleanup must also return its awaitable promptly.
Keep dependencies alive through settlement and cleanup even if the caller's
wait ends. This is not a host shutdown/drain service and adds no quotas,
circuits, HTTP or provider wiring; retrying exists only through the explicit
retry-policy overload.

`ExecuteOnceAsync` and `ExecuteOwnedOnceAsync` also accept a
`LoadBalancingRetryPolicy<TResult>`. Its total attempt limit and fixed backoff
apply only to a `LoadBalancingWorkResult<TResult>` whose `ReplaySafety` is
`ReplaySafe`; `Unknown` (the default) and `NotReplayable` are returned without
another attempt. Each retry releases its lease first, cleans up an owned
discarded value, excludes the attempted endpoint, waits without holding
capacity, and selects again under the same total deadline. Work exceptions and
admission denials are not retried, and later admissions use distinct attempt
IDs.

For DI, the modular overloads configure each pool without repeating its key
inside endpoint callbacks:

```csharp
services.AddLoadBalancing(lb =>
{
    lb.AddPool<Uri>(pool =>
        pool.AddEndpoint("primary", new Uri("https://default.example")));
    lb.AddKeyedPool<Uri>("payments", pool =>
    {
        pool.AddEndpoint("primary", new Uri("https://pay-a.example"), endpoint => endpoint.WithWeight(2))
            .UseRoundRobin();
        pool.AddEndpoint("secondary", new Uri("https://pay-b.example"));
    });
});
```

The default policy for the callback overload is round robin. Explicit
`UsePolicy`, `ConfigurePool`, and `ConfigureSelector` calls apply to that
registration only; the last call for each setting wins within its callback.
Endpoint settings apply only to the named endpoint and otherwise default to
weight one and enabled. A repeated complete registration keeps the first
configuration across legacy, fluent, and callback overloads.

Use `lb.AddKeyedPool<Uri>("payments")` to receive the pool builder directly;
its two-argument `AddEndpoint` returns the endpoint builder. The three-argument
endpoint callback returns the pool. Callback pool registration freezes the
configuration before publishing descriptors. Fluent registration publishes the
descriptors first and freezes their configuration at the first pool or selector
activation. A retained builder cannot mutate a frozen registration, and a
second fluent registration returns a detached builder rather than overriding the
first. Configure before building and resolving the provider.

The root builder owns the service collection. Pool and endpoint builders expose
registration-local configuration and identity, not the service collection; an
endpoint callback cannot use its receiver to publish unrelated DI registrations.

Custom policy factories receive the root provider at selector activation, not
callback time. A DI key selects a registration, not an authorization boundary.

For keyed DI, weighted and affinity policies, coalescing, and lifecycle
details see the [family guide](../README.md). This development project is
outside the release train.
