using System.Collections.Immutable;
using System.Net;
using System;
using System.Text.RegularExpressions;

namespace Wiaoj.ServiceDiscovery.Kubernetes;

public enum EndpointAddressFamily { DualStack, IPv4, IPv6 }

/// <summary>Trusted operator configuration for one Kubernetes Service's EndpointSlices.</summary>
public sealed class KubernetesEndpointSliceOptions {
    private const string MountedIdentity = "/var/run/secrets/kubernetes.io/serviceaccount/";
    public required string Namespace { get; init; }
    public required string ServiceName { get; init; }
    public required string PortName { get; init; }
    public string? ServiceUid { get; init; }
    /// <summary>Optional bounded allowlist of Pod CIDRs. Empty permits eligible unicast addresses from any network.</summary>
    public ImmutableArray<IPNetwork> AllowedPodNetworks { get; init; } = [];
    public EndpointAddressFamily AddressFamily { get; init; }
    public Uri ApiServer { get; init; } = new("https://kubernetes.default.svc");
    public string TokenFile { get; init; } = MountedIdentity + "token";
    public string? CertificateAuthorityFile { get; init; } = MountedIdentity + "ca.crt";

    internal void Validate() {
        if (!IsLabel(Namespace) || !IsLabel(ServiceName) || !IsLabel(PortName))
            throw new ArgumentException("Namespace, service name and named port must be bounded DNS labels.");
        if ((ServiceUid is not null && (string.IsNullOrWhiteSpace(ServiceUid) || ServiceUid.Length > 128 ||
                ServiceUid.Any(char.IsWhiteSpace) || ServiceUid.Any(char.IsControl))) || string.IsNullOrWhiteSpace(TokenFile)
            || (CertificateAuthorityFile is not null && string.IsNullOrWhiteSpace(CertificateAuthorityFile))
            || !Enum.IsDefined(AddressFamily))
            throw new ArgumentException("Invalid EndpointSlice identity, credential path or address family.");
        if (AllowedPodNetworks.IsDefault || AllowedPodNetworks.Length > 64 ||
            AllowedPodNetworks.Any(network => network.BaseAddress is null || network.BaseAddress.IsIPv4MappedToIPv6 ||
                network.BaseAddress.AddressFamily is not (System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6) ||
                (network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && network.BaseAddress.ScopeId != 0)))
            throw new ArgumentException("Configure at most 64 unscoped Pod CIDRs.", nameof(AllowedPodNetworks));
        if (ApiServer is null || !ApiServer.IsAbsoluteUri || ApiServer.Scheme != Uri.UriSchemeHttps ||
            ApiServer.Host.Length == 0 || ApiServer.UserInfo.Length != 0 || ApiServer.AbsolutePath != "/" ||
            ApiServer.Query.Length != 0 || ApiServer.Fragment.Length != 0 || !HasRootOriginSyntax(ApiServer))
            throw new ArgumentException("The Kubernetes API must be a configured HTTPS origin.");
    }

    private static bool HasRootOriginSyntax(Uri origin) {
        const string scheme = "https://";
        string literal = origin.OriginalString;
        if (!literal.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) || literal.Any(char.IsWhiteSpace) || literal.Any(char.IsControl))
            return false;
        ReadOnlySpan<char> authorityAndPath = literal.AsSpan(scheme.Length);
        int separator = authorityAndPath.IndexOfAny("/?#\\".AsSpan());
        ReadOnlySpan<char> authority = separator < 0 ? authorityAndPath : authorityAndPath[..separator];
        return !authority.EndsWith(":".AsSpan(), StringComparison.Ordinal) &&
            (separator < 0 || authorityAndPath[separator..].SequenceEqual("/"));
    }

    internal static bool IsLabel(string? value) => value is { Length: > 0 and <= 63 } &&
        Regex.IsMatch(value, "\\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\\z", RegexOptions.CultureInvariant);
}
