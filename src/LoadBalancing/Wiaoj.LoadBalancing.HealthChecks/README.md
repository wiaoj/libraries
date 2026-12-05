# Wiaoj.LoadBalancing.HealthChecks

Opt-in active readiness for a .NET 11 Load Balancing pool.

1. Construct an `EndpointPool<T>` with
   `EndpointPoolOptions.RequireActiveReadiness = true`.
2. Supply a cancellation-aware probe to `EndpointReadinessMonitor<T>`.
3. Start `RunAsync` with an application-owned shutdown token. Cancel and
   await the monitor before disposing its probe or transport.

The monitor runs one probe at a time and waits the configured interval after
each round. Its timeout is cooperative, not an ability to terminate an
uncooperative callback. The built-in `HttpEndpointReadinessProbe` checks one
fixed origin-root readiness path and does not use cookies, proxies, redirects,
or request credentials. It does not inherit an application's outbound client
policy; supply your own probe if request and readiness traffic need common
transport restrictions.

See [readiness and passive health](../README.md#require-active-readiness-when-needed)
and the [synthetic readiness measurement](../../../benchmarks/Wiaoj.Benchmarks.LoadBalancing.Readiness/README.md).
This development adapter is outside the release train.
