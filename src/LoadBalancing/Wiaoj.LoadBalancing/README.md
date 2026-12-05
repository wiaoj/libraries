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

For keyed DI, weighted and affinity policies, coalescing, and lifecycle
details see the [family guide](../README.md). This development project is
outside the release train.
