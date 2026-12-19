# Wiaoj.ServiceDiscovery

One `IServiceEndpointSource` observes one configured service. Each `EndpointSnapshot` is a **complete replacement**, never a delta. The source owns discovery, readiness and source-specific validation. It does not select a destination, retry application requests, claim capacity, or identify a physical worker from an address.

| Observation | Consumer behavior |
| --- | --- |
| Complete and fresh | Replace membership, including removals. An empty list is an authoritative zero. |
| Withdrawn | Stop using the previous observation immediately: current membership is unknown. |
| Expired, faulted, cancelled, or disposed | Do not retain the last set as a permanent fallback. |

Use the same clock basis as the source. The source owns the validity deadline; check it **at use**, not only when the stream publishes. Revisions are opaque. A reconnection may publish the same revision again, with a renewed deadline. Never parse, increment, sort, or compare them across subscriptions. Treat abnormal stream termination as unknown. A subscription can be cancelled without cancelling other consumers.

```csharp
await foreach (var snapshot in source.WatchAsync(stoppingToken)) {
    // Replace atomically. The receiving component must also check IsFreshAt on reads.
    membership.Replace(snapshot);
}
```

`ServiceEndpoint` is an immutable host/port value. It normalizes case of ASCII DNS names and text representation of IPs; DNS absolute names keep their final dot. URI syntax, noncanonical IPv4 spellings and scoped IPv6 are not accepted. No DNS lookup is performed. Endpoint order is not a priority and must not be used as a routing signal.

The core uses `Wiaoj.Preconditions` for its public guards; it contains no Kubernetes, HTTP transport or load-balancing dependency.
