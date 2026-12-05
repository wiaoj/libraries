# Load-balancing test helpers

`Wiaoj.LoadBalancing.Testing` is an optional, non-packable project. Only tests
and local samples should reference it. It has no dependency on Grafana,
OpenTelemetry, a running service, or a production load-balancing package.

Map backend labels to distinct artificial hosts. Install
`SyntheticBackendHandler` as the inner handler of the real
`LoadBalancedHttpMessageHandler`. The fixture never resolves hostnames or
opens sockets. Each response body contains the selected backend label.
`SetStatus(label, HttpStatusCode.ServiceUnavailable)` makes future requests
return 503; `SetStatus(label, HttpStatusCode.OK)` recovers the fixture backend.
The balancer's own health policy still determines when it routes there again.

To hold a request, create a disposable `Hold(label, timeout)` before sending,
then await `WaitForArrivalAsync`. Assert the pending request or lease state and
dispose the hold to release all waiting requests. Release before first
arrival cancels the arrival waiter. Request cancellation, per-request
timeout, or backend disposal also end pending operations. Use an explicit
timeout and always dispose holds. `GetObservations()` snapshots bounded recent
completions in recorded order, including the backend, response status or
terminal outcome.

Inject the same controllable `TimeProvider` into the pool and the fixture if
desired. The test project uses Microsoft's `FakeTimeProvider` for advancing
cooldowns and timeouts without sleeping; the fixture itself has no clock
package dependency. Do not use this handler to validate sockets, HTTP
framing, or real connection behavior.

Run the focused suite from the repository root:

```powershell
dotnet test --project tests/LoadBalancing/Wiaoj.LoadBalancing.Testing.Tests.Unit/Wiaoj.LoadBalancing.Testing.Tests.Unit.csproj -c Release
```

## Pick the right layer

Use the synthetic fixture for deterministic ordering, cancellation, status
classification, and lease ownership assertions. It is not a substitute for
the [HTTP integration suite](../../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Integration), which
uses ephemeral loopback where sockets and real response lifetimes matter.
The [two-backend pilot](../README.md#two-owned-backends-opt-in-integration-recipe)
verifies routing and quota/no-route semantics using owned services; it does
not benchmark throughput or certify cross-process failover.

The opt-in [loopback chaos suite](../../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/README.md)
covers drain, replacement, and recovery in a controlled lifecycle schedule. The separate
[Linux container suite](../../../tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ContainerChaos/README.md)
exercises real owned backends through container restart. Neither is a synthetic fixture test. Keep CPU throughput and allocation measurement in the separate
benchmarks. See the [primary test matrix](../README.md#run-focused-tests).
