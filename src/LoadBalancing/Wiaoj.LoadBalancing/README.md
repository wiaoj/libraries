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

For DI, the modular overloads configure each pool without repeating its key
inside endpoint callbacks:

```csharp
services.AddLoadBalancing(lb =>
{
    lb.AddPool<Uri>(pool =>
        pool.AddEndpoint("primary", new Uri("https://default.example")));
    lb.AddKeyedPool<Uri>("payments", pool =>
        pool.AddEndpoint("primary", new Uri("https://pay-a.example"), endpoint => endpoint.WithWeight(2))
            .AddEndpoint("secondary", new Uri("https://pay-b.example"))
            .UseRoundRobin());
});
```

The default policy for the callback overload is round robin. Explicit
`UsePolicy`, `ConfigurePool`, and `ConfigureSelector` calls apply to that
registration only; the last call for each setting wins within its callback.
Endpoint settings apply only to the named endpoint and otherwise default to
weight one and enabled. A repeated complete registration keeps the first
configuration across both legacy and callback overloads. Endpoint definitions
are snapshotted before descriptors are published; custom policy factories
receive the root provider at selector activation, not callback time. A DI key
selects the registration; it is not an authorization boundary.

For keyed DI, weighted and affinity policies, coalescing, and lifecycle
details see the [family guide](../README.md). This development project is
outside the release train.
