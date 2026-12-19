# Wiaoj.ServiceDiscovery.Kubernetes

Use a Kubernetes Service's `discovery.k8s.io/v1` EndpointSlices as an
`IServiceEndpointSource`. This package depends on the Wiaoj discovery core
and Wiaoj.Net for IP scope classification, plus .NET HTTP/JSON/TLS APIs. It
has no Kubernetes SDK or other discovery stack dependency.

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
own LIST/watch session; share a core `ServiceMembershipView` for a scope rather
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
ServiceAccount mount. A bounded projected token is reread on each request and may have a single
trailing LF or CRLF, not embedded or surrounding whitespace. The private CA
file must contain only complete certificate PEM blocks, up to 64 certificates
and 256 KiB. It is reread on a new session, and an active session refreshes its
TLS handler during a complete LIST at the first watch boundary after two minutes.
A partial or unreadable replacement withdraws membership rather than keeping
part of the bundle or silently using system trust.

For a trusted external origin, set `ApiServer` to an absolute root-only HTTPS
origin with no user info, base path, query or fragment; configure `TokenFile`
and either `CertificateAuthorityFile` or `null` for operating-system trust. The private-CA path does not check revocation
because mounted private CA bundles do not establish a revocation service; rotate
the root and restart observers for urgent trust changes. Server hostname,
certificate chain and server-auth use are checked. Redirects, system proxies,
cookies, plain HTTP and automatic credential discovery are not supported.

## Observation semantics

- A LIST with continuation publishes only after all pages agree on the exact
  opaque resourceVersion. An empty final inventory is authoritative. A present
  zero-backend `endpoints: []` or `endpoints: null` contributes no members; a
  missing field or other type in a matched slice invalidates the observation.
  A zero-backend watch update or sparse deletion tombstone alone preserves the prior lease, even
  when it arrives on a new timely WATCH. Ordinary observations on a new WATCH
  may use that stream's request-start anchor; buffered frames on the same
  stream share its anchor and do not extend its original expiry. From
  there, watch changes are applied by EndpointSlice UID and republished as
  whole snapshots. Duplicates across overlapping slices do not add weight.
- Only explicit ready, non-terminating addresses on the chosen named TCP port
  are eligible. `PortName` is the nonempty Kubernetes DNS label on [ServicePort](https://kubernetes.io/docs/reference/kubernetes-api/core/service-v1/)
  and [EndpointPort](https://kubernetes.io/docs/reference/kubernetes-api/discovery/endpoint-slice-v1/),
  not a Pod container port name. Ambiguous named ports are excluded. The configured IP family
  must agree with both the object's addressType and its IP literal. Loopback,
  unspecified, link-local, broadcast, multicast, benchmark, reserved, scoped
  and IPv4-translated addresses are rejected. `AllowedPodNetworks` can further
  restrict eligible unicast addresses to up to 64 operator-defined Pod CIDRs. An
  empty allowlist preserves normal private, CGNAT and public unicast scope. FQDN addresses are validated as Kubernetes DNS1123 names but are never selected or resolved. Structurally malformed required
  fields in a matched slice invalidate the observation; a well-formed but
  ineligible endpoint does not. A Service that opts in to
  `publishNotReadyAddresses` cannot use EndpointSlice ready as proof of app health.
- Watch reconnects use the last opaque cursor while the lease permits; quiet
  watches refresh through a full LIST. Bookmarks update the cursor. HTTP/stream
  errors (including 410 and authentication loss), malformed frames, inconsistent
  pagination, and cap violations withdraw the whole membership before retry.
  Failure delay grows from one to 16 seconds with up to 250 ms of jitter and
  resets only after an authoritative observation. Quiet EOF alone cannot renew
  authority. Buffered frames and a periodic relist must complete before the
  previous observation's monotonic 45-second lease and their request deadlines;
  the consumer must also enforce the published expiry. For strict elapsed expiry,
  use the core `ServiceMembershipView`, which fences each delivery with a
  local monotonic deadline as well as its UTC validity interval. The budget for a fresh
  LIST starts before its first request, and frames on one WATCH all share its
  original stream-open budget; publication exposes only the remaining lifetime.
  No API round trip is added to each consumer request.
- Scope: 50 slice objects requested per page; at most 256 slices and 16,384
  eligible address/port entries before cross-slice deduplication. List pages
  and watch events are limited to 4 MiB and 1 MiB respectively; watch JSON must
  be LF/CRLF-delimited, with a truncated frame treated as loss. A complete LIST
  uses one deadline of at most 15 seconds across every page; watch requests 20
  seconds server time and enforce a 25-second client deadline. Cancellation
  propagates before publication. To stop a pending read, cancel the subscriber
  token, await the pending `MoveNextAsync` (handling cancellation), and then
  dispose the enumerator. Do not call `DisposeAsync` concurrently with a read.

Protocol references: [Kubernetes API concepts](https://kubernetes.io/docs/reference/using-api/api-concepts/),
[EndpointSlice conditions and ownership](https://kubernetes.io/docs/concepts/services-networking/endpoint-slices/).

The dedicated `service-discovery-kubernetes.yml` workflow uses a disposable
loopback kind cluster, scoped token and trusted test CA. It does not contact an
existing cluster or deploy anything from this adapter.

## Diagnostics

Subscribe to the `Wiaoj.ServiceDiscovery.Kubernetes` meter. The
`service_discovery.kubernetes.withdrawals` counter has one bounded `reason`
attribute: `unauthenticated`, `forbidden`, `cursor_expired`, `throttled`,
`timeout`, `identity`, `invalid_observation`, `transport`, `api_rejected`, or
`stream_ended`. Cancellation requested by the subscriber does not count as
an observation loss. Kubernetes HTTP statuses and supported watch status codes
map to the same reasons; arbitrary API messages are not recorded.

`service_discovery.kubernetes.lists` counts accepted complete LIST observations,
including relists. Its change over time shows whether LIST is still succeeding.
`service_discovery.kubernetes.watch_attempts` counts attempts to open a watch.
The corresponding `latest_list_at` (Unix time), `latest_list_duration`, and
`latest_list_lease_remaining` gauges use seconds and describe the latest
accepted LIST in the process. They are not histograms or per-scope state.
Metrics use bounded, process-local counters and a latest sample. The provider
does not invoke exporter callbacks or queue one event per observation. No credentials, URLs, cursor, namespace, or endpoint are
attached as metric tags. Traffic behavior is unchanged: on loss the source
withdraws membership regardless of the reason.
