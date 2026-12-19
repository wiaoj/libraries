# Wiaoj.LoadBalancing.ServiceDiscovery

Optional bridge that applies complete `Wiaoj.ServiceDiscovery` observations to an
existing `Wiaoj.LoadBalancing` endpoint pool.

- A complete observation replaces the pool's membership as a unit. An empty complete
  observation is authoritative and clears it.
- A withdrawal clears the pool and ends authority for that incarnation: a later complete
  observation is ignored until a new incarnation arrives. A temporary unavailability
  (`MarkUnavailable`) also clears the pool, but the same incarnation may recover.
- Deliveries are fenced by source incarnation: a late callback from a replaced
  subscription is rejected, and a reconnect cannot resurrect withdrawn members.
- Revisions are opaque. A repeated revision within one incarnation is a no-op; revisions
  are never compared across subscriptions.
- An expired observation is not applied. Consumers keep their own freshness policy.
- `IEndpointPool.UpdateEndpoints` preserves active counts for matching IDs and equal
  endpoints, so outstanding leases finish while new work stops for removed members.

The bridge does not own Kubernetes authentication, EndpointSlice parsing, retry policy
or the pool's selector. It is transport-neutral and works with any
`IServiceEndpointSource` implementation.
