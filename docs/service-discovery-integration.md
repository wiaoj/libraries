# Service discovery integration

Service discovery is the complete membership of one configured logical service. It answers
which endpoints a caller may consider; it does not choose an endpoint, implement traffic
policy, perform retries on application requests, or identify a worker incarnation.

## Review boundaries

1. [Provider-neutral contracts (#643)](https://github.com/wiaoj/libraries/pull/643):
   complete immutable snapshots, including known-empty sets, withdrawal and explicit expiry.
   Revisions are opaque within a subscription; fence the current subscriber when replacing it.
2. [Kubernetes EndpointSlices (#644)](https://github.com/wiaoj/libraries/pull/644):
   one configured namespace and Service, read-only scoped API access, bounded LIST/WATCH
   reconciliation, and only eligible IP endpoints. Vendor configuration and credentials remain
   in this adapter.

3. **Configured endpoints** for development, a host with explicitly configured addresses, or
   a Compose network, with validated named startup options. The source does not discover
   health or container topology; its explicit endpoint inventory is restarted to change it.

The eventual [LoadBalancing adapter (#642)](https://github.com/wiaoj/libraries/issues/642)
is not part of this integration. Do not put selection, capacity or retry decisions into either
package to make the two layers easier to merge.

## Promotion checks

Integrate the contract before its provider. Before promoting the combined branch to
`main`, confirm the exact combined revision passes the library test inventory and
the Kubernetes job against a disposable Kind cluster, not only mocked API responses.
Verify that known-empty, unknown, and expired membership are distinct, a withdrawn
subscription cannot leave stale routes active, and a scoped service account cannot list
after the fixture's RoleBinding is revoked. Report what was exercised in that fixture
separately from production and dual-stack reachability. Package publication is a separate
decision; none of these packages should enter the release train through this integration.

The additional Kind acceptance uses a separate namespaced Deployment and Service
with a pinned, disposable HTTP responder. The .NET probe dials physical Pod IPs
from the isolated node network. It verifies identity before and after a rolling
update; then it stalls only its Kubernetes connection and verifies that
membership no longer admits new requests after its lease. Direct control
traffic proves that the new Pod is still available while discovery stops
admitting it. This is a consumer contract check, not the production
LoadBalancing adapter, a continuous availability benchmark, or a live cluster.
