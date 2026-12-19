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
