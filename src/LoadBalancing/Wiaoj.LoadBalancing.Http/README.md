# Wiaoj.LoadBalancing.Http

The async HTTP adapter for a host-owned `ILoadBalancer<Uri>`. It selects a
configured backend, forwards the request using the supplied inner handler,
and restores the caller's original `RequestUri`. The selected endpoint ID is
local diagnostics, not a receipt or transmitted HTTP header.

The default lease covers request initiation through response headers. Set
`LoadBalancedHttpOptions.HoldLeaseThroughResponseBody` to include buffering
and reads through EOF, or terminal disposal after active work settles. A
resumable body read failure or cancellation does not by itself release
capacity; resume the stream or dispose the response.

Configure the real HTTP transport explicitly: the adapter is not an egress
or TLS policy, and underlying redirects can change routing. It does not add
retries or quotas. See the [family HTTP recipe](../README.md#use-the-http-adapter)
and [local two-backend example](../README.md#two-owned-backends-opt-in-integration-recipe).
This project is outside the release train.
