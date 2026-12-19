# Wiaoj.LoadBalancing.ServiceDiscovery

Optional bridge that applies complete `Wiaoj.ServiceDiscovery` observations to an
existing `Wiaoj.LoadBalancing` endpoint pool.

- A complete observation replaces the pool's membership as a unit. An empty complete
  observation is authoritative and clears it.
- A withdrawal clears the pool. A later fresh complete observation in the same
  incarnation is the source recovering; an expired replay is rejected by the freshness
  check, so a stale observation cannot resurrect members. `MarkUnavailable` clears the
  pool for a temporary loss without marking a withdrawal.
- `Apply` and `MarkUnavailable` are serialized by an internal lock.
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

## Ordering, startup and disposal

Observations are applied in the order the source delivers them; revisions are opaque and
are never sorted. A reconnect must use a higher incarnation (the hosted service does
this), which discards late deliveries from the previous subscription. The target pool
must already be registered: the bridge replaces membership and never creates a pool.
Cancelling or disposing the subscription stops the loop before another pool update.
Leases already granted by the pool belong to their callers and are not cancelled by a
membership update.
