# Load Balancing container lifecycle check (#479)

This opt-in Linux correctness suite creates exactly two disposable HTTP backend containers on the local
Docker daemon. The normal combined test filter and the in-process loopback chaos coverage are unchanged.
This is not a throughput benchmark or production pilot.

From the repository root, with the pinned .NET SDK and a local Linux Docker daemon at
`/var/run/docker.sock`:

```sh
project=tests/LoadBalancing/Wiaoj.LoadBalancing.Tests.ContainerChaos/Wiaoj.LoadBalancing.Tests.ContainerChaos.csproj
dotnet build "$project" -c Release -p:GeneratePackageOnBuild=false
dotnet test --project "$project" -c Release --no-build --no-restore --minimum-expected-tests 1 --output Detailed
```

The project builds a tiny, non-publishable ASP.NET Core test backend and copies its three runtime files into
each container. The runner uses the .NET 11.0.0 ASP.NET runtime image, random host ports bound only to IPv4
loopback, and an ephemeral local control token. It does not mount the socket into either backend, use service
credentials, or send application traffic outside the two test endpoints. An empty Docker cache needs the
runtime and Testcontainers resource-reaper images. Explicit execution fails if Docker is unavailable; the
dedicated Ubuntu job does not treat a skipped test as evidence.

1. Keep an admitted HTTP body open on A1. Drain A and verify new requests reach B before A1's body is allowed to finish.
2. After the body finishes, assert A1's lease count returns to zero and only then stop A; B still serves requests.
3. Restart that same container and re-add logical A via the public pool. This creates a new generation even when
   Docker reuses the host port. Observe an actual `503` readiness response and B-only traffic until a gated
   readiness round has confirmed A2.
4. Keep live A2/B bodies open, explicitly dispose the retired A1 body/response, and verify A2's active lease is
   unchanged. Complete both and require zero active leases for retired and current entries.

HTTP body prefixes and completion, container start/stop completion, and the readiness scheduler's next-round
acknowledgment order the assertions. Bounded deadlines are test/cleanup safety limits, not performance
thresholds. The test log records backend process identities, addresses, actual readiness and lease transitions;
Testcontainers removes the owned containers and its resource reaper remains enabled.
