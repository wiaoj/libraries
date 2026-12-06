# Outbound hostname allowlist

To restrict a client to known DNS names as well as its existing network and port policy:

```csharp
OutboundNetworkPolicy partner = OutboundNetworkPolicy.WebOnly with {
    AllowedHosts = new HashSet<string> {
        "partner.example",
        "*.partner.example"
    }
};

services.AddHttpClient<PartnerClient>().AddOutboundNetworkPolicy(partner);
```

The exact name covers the apex; the wildcard covers a single child such as
`api.partner.example`, but not `west.api.partner.example`. Names are matched
case-insensitively in their ASCII IDN form and may have a final root dot.
Rules are validated and snapshotted at construction. `null` preserves the
previous behavior, an empty set denies all names, and IP literals are not
admitted when an allowlist is present.

A name match never bypasses the port or network checks. The hostname is
checked before DNS at preflight and TCP connection time, while the address
rules still check the resolved address before dialing. The address-only
`IsAllowed(IPAddress)` overload does not evaluate a hostname. Check the URL
with `CheckHostAsync(Uri)` when both hostname and port are available; use
the network policy on the actual handler as well.

With `AddProxiedDestinationCheck`, the request URL is checked before being
sent to the proxy. A proxy may resolve the name differently; it must still
enforce its own network egress restrictions. Disable automatic redirects on
the inner transport and send each redirect hop through the policy as a new
request. The named registration requires a known framework primary transport
with automatic redirects disabled; custom primary transports are not supported.
If you compose `ProxiedDestinationCheckHandler` directly instead, you are
responsible for preserving that boundary in your handler chain. The direct TCP policy applies where a socket
is opened, not on every request that reuses a pooled connection. The
direct policy requires the request to use the configured TCP connect
callback; do not claim protection for transports that do not invoke it
(such as HTTP/3 or custom transports).

Hostname refusals have reason `Host` and emit the bounded metric tag
`reason=host`; host strings are not used as metric tags.
