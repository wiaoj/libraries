# Wiaoj.ServiceDiscovery.Kubernetes

Use a Kubernetes Service's `discovery.k8s.io/v1` EndpointSlices as an
`IServiceEndpointSource`. This package depends on the Wiaoj discovery core
and Wiaoj.Net for IP scope classification, plus .NET HTTP/JSON/TLS APIs, not on a Kubernetes SDK or another discovery stack.

```csharp
using Wiaoj.ServiceDiscovery;
using Wiaoj.ServiceDiscovery.Kubernetes;

IServiceEndpointSource source = new KubernetesEndpointSliceSource(new() {
    Namespace = "discovery",
    ServiceName = "preview",
    PortName = "http",
    AddressFamily = EndpointAddressFamily.DualStack
});

await foreach (EndpointSnapshot snapshot in source.WatchAsync(stoppingToken)) {
    // Pass the whole observation to a consumer. Never append its endpoints to an old set.
    // Withdrawal and expired snapshots mean no eligible members; complete empty is authoritative.
}
```

Register one source per configured scope in the host. Each enumerator opens its
own LIST/watch session; share the core membership consumer for a scope rather
than opening a watch for each request. EndpointSlice addresses and ports are
connections to the endpoint, not the Service's virtual IP or public port.

## Identity, transport, and permissions

Use a dedicated ServiceAccount with namespace-bound `list` and `watch` access
to EndpointSlices ([example RBAC](examples/rbac.yaml)). The name label selector
is a filtering rule, **not** a Kubernetes authorization boundary; the account
can read all EndpointSlices in the Role's namespace. Only trusted controllers
should be allowed to write these slices. If Service recreation must not inherit
old membership, configure `ServiceUid` from the current Service's UID and
update that configured identity explicitly when replacing it. Without the UID,
namespace plus Service name is the configured identity.

The default client uses the projected token and CA under the Kubernetes
ServiceAccount mount. The token is reread per request; private CA roots are read
on establishing a new observation session. For a trusted external HTTPS origin,
set `ApiServer`, `TokenFile`, and either `CertificateAuthorityFile` or
`null` for operating-system trust. The private-CA path does not check revocation
because mounted private CA bundles do not establish a revocation service; rotate
the root and restart observers for urgent trust changes. Server hostname,
certificate chain and server-auth use are checked. Redirects, system proxies,
cookies, plain HTTP and automatic credential discovery are not supported.

## Observation semantics

- A LIST with continuation publishes only after all pages agree on the exact
  opaque resourceVersion. An empty final inventory is authoritative. From
  there, watch changes are applied by EndpointSlice UID and republished as
  whole snapshots. Duplicates across overlapping slices do not add weight.
- Only explicit ready, non-terminating addresses on the chosen named TCP port
  are eligible. Ambiguous named ports are excluded. The configured IP family
  must agree with both the object's addressType and its IP literal. Loopback,
  unspecified, link-local, broadcast, multicast, benchmark, reserved, scoped
  and IPv4-translated addresses are rejected. `AllowedPodNetworks` can further
  restrict eligible unicast addresses to up to 64 operator-defined Pod CIDRs. An
  empty allowlist preserves normal private, CGNAT and public unicast scope. FQDN address types are not supported. A Service that opts in to
  `publishNotReadyAddresses` cannot use EndpointSlice ready as proof of app health.
- Watch reconnects use the last opaque cursor while the lease permits; quiet
  watches refresh through a full LIST. Bookmarks update the cursor. HTTP/stream
  errors (including 410 and authentication loss), malformed frames, inconsistent
  pagination, and cap violations withdraw the whole membership before retry.
  Unobserved transport failure is bounded by the 45-second snapshot lease; the
  consumer must enforce it. No API round trip is added to each consumer request.
- Scope: 50 slice objects requested per page; at most 256 slices and 16,384
  eligible address/port entries before cross-slice deduplication. List pages
  and watch events are limited to 4 MiB and 1 MiB respectively. Complete LIST
  deadline is 15 seconds; watch requests 20 seconds server time and enforce a
  25-second client deadline. Cancel the enumerator on host shutdown.

Protocol references: [Kubernetes API concepts](https://kubernetes.io/docs/reference/using-api/api-concepts/),
[EndpointSlice conditions and ownership](https://kubernetes.io/docs/concepts/services-networking/endpoint-slices/).

The dedicated `service-discovery-kubernetes.yml` workflow uses a disposable
loopback kind cluster, scoped token and trusted test CA. It does not contact an
existing cluster or deploy anything from this adapter.
