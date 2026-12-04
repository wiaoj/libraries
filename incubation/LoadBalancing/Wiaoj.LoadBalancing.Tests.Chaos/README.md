# Load Balancing chaos test (opt-in)

From the repository root with the SDK pinned in `global.json`:

```sh
dotnet test --project incubation/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/Wiaoj.LoadBalancing.Tests.Chaos.csproj -c Release -p:GeneratePackageOnBuild=false -- --output Detailed
```

If the .NET CLI's named-pipe transport is unavailable, build and run the same executable directly:

```sh
dotnet build incubation/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/Wiaoj.LoadBalancing.Tests.Chaos.csproj -c Release -p:GeneratePackageOnBuild=false
dotnet incubation/LoadBalancing/Wiaoj.LoadBalancing.Tests.Chaos/bin/Release/net11.0/Wiaoj.LoadBalancing.Tests.Chaos.dll --output Detailed --progress off
```

The project is intentionally absent from the incubation solution and its fast CI suite. It runs one fixed schedule, not random load or a performance benchmark. The numbered test output records the schedule for diagnosing or replaying a failure; no seed is required. Explicit barriers release readiness and response bodies, and the test clock advances one probe round. Real safety deadlines bound a stuck test; they do not order the scenario.

Three test-owned Kestrel listeners on ephemeral loopback ports act as original A, replacement A, and B. The custom readiness callback reports an injected failure for B, then later permits recovery. The scenario keeps A's streamed response open, drains and replaces A, proves neither A's retired generation nor any unready target receives new requests, and holds the replacement's lease while finishing the original body. It then proves both recovered endpoints serve real HTTP and the original and current leases all reach zero. No external service, proxy, retry policy, shared port or production fault injection is used.
