using System.Globalization;

namespace Wiaoj.LoadBalancing.Resilience.Internal;

// Scope keys are stable strings with explicit length prefixes so pool and endpoint identities cannot
// collide when one contains the separator of the other. A DI key is a registration identity here,
// not an authorization or tenant-isolation boundary.
internal static class LoadBalancingResilienceScope {
    private const string Prefix = "wiaoj-lb:resilience:v1";

    public static string ForServiceKey(object? serviceKey) {
        string identity = serviceKey switch {
            null => "unkeyed",
            string text => "string:" + text,
            _ => "type:" + (serviceKey.GetType().FullName ?? serviceKey.GetType().Name) + ":" +
                Convert.ToString(serviceKey, CultureInfo.InvariantCulture)
        };
        return ForIdentity(identity);
    }

    public static string ForPoolId(LoadBalancingPoolId poolId) => ForIdentity("pool:" + poolId.Value);

    public static string EndpointKey(string scope, EndpointId endpointId) =>
        string.Create(CultureInfo.InvariantCulture, $"{scope}:endpoint:{endpointId.Value.Length}:{endpointId.Value}");

    private static string ForIdentity(string identity) =>
        string.Create(CultureInfo.InvariantCulture, $"{Prefix}:{identity.Length}:{identity}");
}
