# IP networks and intervals

Use `System.Net.IPNetwork` for CIDR and keep IPv4 and IPv6 separate:

```csharp
using System.Net;
using Wiaoj.Net;

IPNetwork block = IPNetwork.Parse("192.0.2.0/24");
if (block.TrySplit(out IPNetwork lower, out IPNetwork upper)) {
    // lower and upper are the two /25s, in ascending order.
    bool joined = lower.TryAggregate(upper, out IPNetwork original);
}
```

`ContainsNetwork` checks the entire second network. `Overlaps` and `TryIntersect` test for a common address. On overlap, the more specific block is the intersection. `TryAggregate` succeeds only for an exact single-CIDR union: equal blocks, containment, or two siblings. Merely adjacent blocks need not be siblings; neither an address gap nor extra addresses are silently included. A host CIDR (/32 or /128) cannot be split. These operations treat IPv4-mapped IPv6 as IPv6.

If configuration explicitly accepts a range, use the separate inclusive `IPAddressRange`:

```csharp
IPAddressRange range = IPAddressRange.Parse("192.0.2.9-192.0.2.27");
bool includesStart = range.Contains(IPAddress.Parse("192.0.2.9")); // true
```

`TryParse` accepts the same syntax and returns false for reversed bounds, mixed families, shorthand IPv4, brackets, or a scoped IPv6 address. Spaces around the bounds are allowed. There is no address-count promise for the entire IPv6 space, which contains more than `UInt128.MaxValue` addresses.

For a startup configuration diagnostic, call `policy.FindNetworkConflicts()` and log the returned distinct allow/block pairs and intersections in the application. Allow/block overlaps can be intentional; this function **does not alter** the policy, and blocked destinations still win. It is a static same-family CIDR check, not a simulation of port, hostname, scope, translation, tunnel, or combined-rule effects. Do not call it for every request.
