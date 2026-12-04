using System.Net;
using Wiaoj.Preconditions;

namespace Wiaoj.Net;

/// <summary>An explicit allow and block CIDR with their nonempty intersection.</summary>
/// <param name="AllowedNetwork">The configured allow rule.</param>
/// <param name="BlockedNetwork">The configured block rule.</param>
/// <param name="Intersection">The same-family address set covered by both rules.</param>
public readonly record struct OutboundNetworkConflict(IPNetwork AllowedNetwork, IPNetwork BlockedNetwork, IPNetwork Intersection);

/// <summary>Optional configuration diagnostics for an outbound network policy.</summary>
public static class OutboundNetworkPolicyDiagnostics {
    /// <summary>Finds unique same-family CIDR overlaps between explicit allow and block rules, in configuration order.</summary>
    /// <remarks>
    /// The policy deliberately permits these combinations; blocked addresses still win. This diagnostic does not account
    /// for address scopes, carried or translated addresses, host names, ports, or the combined effect of several blocks.
    /// Call once at configuration time, not on the request path.
    /// </remarks>
    public static IReadOnlyList<OutboundNetworkConflict> FindNetworkConflicts(this OutboundNetworkPolicy policy) {
        Preca.ThrowIfNull(policy);
        List<OutboundNetworkConflict> conflicts = [];
        HashSet<OutboundNetworkConflict> seen = [];
        foreach(IPNetwork allowed in policy.AllowedNetworks) {
            foreach(IPNetwork blocked in policy.BlockedNetworks) {
                if(allowed.TryIntersect(blocked, out IPNetwork intersection)) {
                    OutboundNetworkConflict conflict = new(allowed, blocked, intersection);
                    if(seen.Add(conflict)) {
                        conflicts.Add(conflict);
                    }
                }
            }
        }

        return conflicts.AsReadOnly();
    }
}
