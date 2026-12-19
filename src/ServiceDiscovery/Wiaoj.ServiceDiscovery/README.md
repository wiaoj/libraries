# Wiaoj.ServiceDiscovery

One `IServiceEndpointSource` observes one configured service. Each `EndpointSnapshot` is a **complete replacement**, never a delta. The source owns discovery, readiness and source-specific validation. It does not select a destination, retry application requests, claim capacity, or identify a physical worker from an address.

| Observation | Consumer behavior |
| --- | --- |
| Complete and fresh | Replace membership, including removals. An empty list is an authoritative zero. |
| Withdrawn | Stop using the previous observation immediately: current membership is unknown. |
| Expired, faulted, cancelled, or disposed | Do not retain the last set as a permanent fallback. |

Use the same clock basis as the source. The source owns the validity deadline; check it **at use**, not only when the stream publishes. Revisions are opaque. A reconnection may publish the same revision again, with a renewed deadline. Never parse, increment, sort, or compare them across subscriptions. A repeated host/port does **not** establish process incarnation, even within one subscription.

The sample below keeps an observation per subscription. Installing a new slot detaches the old subscription immediately; its delayed callbacks and `finally` cannot publish to, or clear, the replacement. When the **current** stream completes (normally or exceptionally), is cancelled or disposed, its observation is no longer usable. One subscription's cancellation does not cancel others. Consumers should handle failures at their own lifecycle boundary.

```csharp
using Wiaoj.ServiceDiscovery;

sealed class MembershipView(TimeProvider clock) {
    private sealed class Subscription {
        internal EndpointSnapshot? Latest;
    }

    private Subscription? current;

    public async Task ObserveAsync(IServiceEndpointSource source, CancellationToken cancellationToken) {
        var mine = new Subscription();
        Interlocked.Exchange(ref current, mine);
        try {
            await foreach (var snapshot in source.WatchAsync(cancellationToken)) {
                Volatile.Write(ref mine.Latest, snapshot);
            }
        }
        finally {
            Interlocked.CompareExchange(ref current, null, mine);
        }
    }

    // null = unknown; a fresh observation can contain zero endpoints.
    public EndpointSnapshot? Read() {
        var slot = Volatile.Read(ref current);
        if (slot is null) return null;
        var observation = Volatile.Read(ref slot.Latest);
        if (observation?.IsFreshAt(clock.GetUtcNow()) != true) return null;
        return ReferenceEquals(slot, Volatile.Read(ref current)) ? observation : null;
    }
}
```

`ServiceEndpoint` is an immutable host/port value. It normalizes case of ASCII DNS names and text representation of IPs; DNS absolute names keep their final dot. URI syntax, noncanonical IPv4 spellings and scoped IPv6 are not accepted. No DNS lookup is performed. Endpoint order is not a priority and must not be used as a routing signal.

The core uses `Wiaoj.Preconditions` for its public guards; it contains no Kubernetes, HTTP transport or load-balancing dependency.
