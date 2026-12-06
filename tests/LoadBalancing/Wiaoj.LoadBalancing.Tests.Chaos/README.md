# Load Balancing chaos test (opt-in)

From the repository root with the SDK pinned in `global.json`:

```sh
dotnet test --project tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/Wiaoj.LoadBalancing.Tests.Chaos.csproj -c Release -p:GeneratePackageOnBuild=false -- --output Detailed
```

If the .NET CLI's named-pipe transport is unavailable, build and run the same executable directly:

```sh
dotnet build tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/Wiaoj.LoadBalancing.Tests.Chaos.csproj -c Release -p:GeneratePackageOnBuild=false
dotnet tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/bin/Release/net11.0/Wiaoj.LoadBalancing.Tests.Chaos.dll --output Detailed --progress off
```

The project is intentionally absent from the main solution and its fast CI suite. It runs fixed schedules, not random load or a performance benchmark. The numbered test output records the schedule for diagnosing or replaying a failure; no seed is required. Explicit barriers release readiness and response bodies, and the test clock advances one probe round. Real safety deadlines bound a stuck test; they do not order the scenario.

The drain/replacement scenario uses three test-owned Kestrel listeners on ephemeral loopback ports act as original A, replacement A, and B. The custom readiness callback reports an injected failure for B, then later permits recovery. The scenario keeps A's streamed response open, drains and replaces A, proves neither A's retired generation nor any unready target receives new requests, and holds the replacement's lease while finishing the original body. It then proves both recovered endpoints serve real HTTP and the original and current leases all reach zero. No external service, proxy, retry policy, shared port or production fault injection is used.

## Readiness down/up under a fixed request schedule

`ReadinessTrafficScenario` uses two test-owned loopback listeners and the production HTTP readiness monitor and adapter. Four sequential work requests run in each phase: both healthy, A unready, A's recovery probe waiting, and A recovered. The expected A/B counts are **2/2, 0/4, 0/4, 2/2**. Explicit timers and one probe barrier order the phases; no sleep or request-per-second threshold drives the result.

While A is excluded, two extra requests make B return fixture-defined **502** and **504**. The observer asserts those are actual responses from B, not mappings of readiness failure or local no-route. It also checks physical request counts (A=4, B=14) and zero leases at the end. An outer cancellation deadline bounds a stuck run.

Run only this scenario, using the same project command above and adding `--filter-class '*ReadinessTrafficScenario'` to the arguments after `--`. Output includes phase counts, response status, backend, and diagnostic elapsed real time from just before `SendAsync` through completion of the response body read. These durations are not service recovery time or performance gates. The virtual clock moves only at probe-round boundaries.

The reusable [test-only helper](../../../src/LoadBalancing/Wiaoj.LoadBalancing.Testing.Chaos/README.md) does not need a network, deployment, system time change, or external service. The runnable scenario starts its own listeners; no existing service is touched.
