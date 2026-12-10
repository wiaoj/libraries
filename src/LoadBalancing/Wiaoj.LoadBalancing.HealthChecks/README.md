# Wiaoj.LoadBalancing.HealthChecks

Opt-in active readiness for a .NET 11 Load Balancing pool.

1. Construct an `EndpointPool<T>` with
   `EndpointPoolOptions.RequireActiveReadiness = true`.
2. Supply a cancellation-aware probe to `EndpointReadinessMonitor<T>`.
3. Start `RunAsync` with an application-owned shutdown token, or explicitly
   register a hosted monitor as below. For manual use, cancel and await the
   monitor before disposing its probe or transport.

## Host-managed HTTP readiness

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.HealthChecks;
using Wiaoj.LoadBalancing.Policies;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddLoadBalancing(lb => {
    lb.AddPool<Uri>(
        [new(EndpointId.From("worker"), new Uri("http://localhost:5001/application/"))],
        _ => new RoundRobinPolicy<Uri>(),
        options => options.Pool = new() { RequireActiveReadiness = true });
    lb.AddHttpEndpointReadinessMonitor("/health/ready",
        interval: TimeSpan.FromSeconds(5), timeout: TimeSpan.FromSeconds(1));
});
using var host = builder.Build();
await host.RunAsync();
```

Register the pool first. Host startup starts the monitor without waiting for
readiness; the pool stays unready until a successful probe. A pool without
`RequireActiveReadiness` fails host startup. `AddPool` alone starts no monitor.
For a keyed URI pool, use `AddKeyedHttpEndpointReadinessMonitor(poolKey, path,
interval, timeout)`. Different keys have separate monitors; repeating a complete
registration keeps the first configuration and does not add another loop.

## Application probe

For any endpoint type, resolve a singleton-safe probe delegate from DI:

```csharp
// After registering a readiness-enabled EndpointPool<Worker> through AddPool:
lb.AddEndpointReadinessMonitor<Worker>(
    sp => sp.GetRequiredService<WorkerProbe>().CheckAsync,
    interval: TimeSpan.FromSeconds(5), timeout: TimeSpan.FromSeconds(1));
// Keyed equivalent: lb.AddKeyedEndpointReadinessMonitor<Worker>(poolKey, ...)
```

The factory runs once per provider when the host activates the monitor. It must
not capture scoped services. DI owns services used by the generic probe; the
HTTP convenience runner owns its dedicated HTTP probe. On shutdown the host
requests cancellation and waits within its normal shutdown budget. The monitor
never detaches its active callback, and its owned HTTP probe is disposed only
after the monitor exits, even if that budget expires first. Custom probes must
honor cancellation so their work ends before DI disposes their dependencies.

The monitor runs one probe at a time and waits the configured interval after
each round. Its timeout is cooperative, not an ability to terminate an
uncooperative callback. The built-in `HttpEndpointReadinessProbe` checks one
fixed origin-root readiness path and does not use cookies, proxies, redirects,
or request credentials. It does not inherit an application's outbound client
policy; supply your own probe if request and readiness traffic need common
transport restrictions.

## Monitor diagnostics

The monitor uses source-generated structured logging through its supplied logger.
A successfully acquired session emits Information event 2111; event 2112 follows
session cleanup with a bounded Canceled/Faulted stop reason. Completed rounds emit
Debug event 2113. `Probed = Ready + NotReady + Discarded`: ready/not-ready counts
refer to accepted observations, while discarded results belong to a replaced or
invalidated registration. Timeout, transient, configuration and unexpected counts
classify all completed callbacks, including discarded callbacks; these are subsets
of the probed count. A plain `false` result is not guessed to be a network or
configuration failure. Caller shutdown does not become a failed probe or a
completed partial-round summary.

Timeout/transient details use Debug event 2110. Configuration/unexpected failures
use Warning event 1 on their first occurrence per reason per run, then Debug on
repetition. Core's actual ready-to-unready transition warning remains separate.
No backend ID, URI, exception object or raw exception message is logged. These
records do not create monitor-lifetime or per-probe tracing spans.

See [readiness and passive health](../README.md#require-active-readiness-when-needed)
and the [synthetic readiness measurement](../../../benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness/README.md).
This development adapter is outside the release train.
