# Wiaoj.ServiceDiscovery

One `IServiceEndpointSource` observes one configured service. Each `EndpointSnapshot` is a **complete replacement**, never a delta. The source owns discovery, readiness and source-specific validation. It does not select a destination, retry application requests, claim capacity, or identify a physical worker from an address.

| Observation | Consumer behavior |
| --- | --- |
| Complete and fresh | Replace membership, including removals. An empty list is an authoritative zero. |
| Withdrawn | Stop using the previous observation immediately: current membership is unknown. |
| Expired, faulted, cancelled, or disposed | Do not retain the last set as a permanent fallback. |

Use the same clock basis as the source. The source owns the validity deadline; check it **at use**, not only when the stream publishes. Revisions are opaque. A reconnection may publish the same revision again, with a renewed deadline. Never parse, increment, sort, or compare them across subscriptions. A repeated host/port does **not** establish process incarnation, even within one subscription.

Use `ServiceMembershipView` to share one subscription across consumers. It
captures the remaining validity at delivery and enforces both elapsed time
and the source's UTC interval at use. Once a delivery is discarded because its
validity passed, moving UTC backwards cannot re-admit it.

```csharp
using Wiaoj.ServiceDiscovery;

var view = new ServiceMembershipView(clock); // same TimeProvider as the source
Task observation = view.ObserveAsync(source, stoppingToken);

// On each request: null means unknown. A complete observation may be empty.
EndpointSnapshot? membership = view.Read();

// At the host's lifecycle boundary: cancel stoppingToken, await observation,
// and handle cancellation or source failure according to the host's policy.
```

Installing a new subscription detaches the previous one immediately but does
not cancel it. The previous caller still owns cancellation. Neither delayed
observations nor cleanup from the previous subscription affect the replacement.
As with any snapshot, do not cache the result of `Read()` past a routing decision.

`ServiceEndpoint` is an immutable host/port value. It normalizes case of ASCII DNS names and text representation of IPs; DNS absolute names keep their final dot. URI syntax, noncanonical IPv4 spellings and scoped IPv6 are not accepted. No DNS lookup is performed. Endpoint order is not a priority and must not be used as a routing signal.

The core uses `Wiaoj.Preconditions` for its public guards and `Wiaoj.Net` for canonical host/IP text parsing; it contains no Kubernetes, HTTP transport or load-balancing dependency.
