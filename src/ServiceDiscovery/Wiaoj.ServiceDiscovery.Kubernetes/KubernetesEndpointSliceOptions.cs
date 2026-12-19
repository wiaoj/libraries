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
    public EndpointAddressFamily AddressFamily { get; init; }
    public Uri ApiServer { get; init; } = new("https://kubernetes.default.svc");
    public string TokenFile { get; init; } = MountedIdentity + "token";
    public string? CertificateAuthorityFile { get; init; } = MountedIdentity + "ca.crt";

    internal void Validate() {
        if (!IsLabel(Namespace) || !IsLabel(ServiceName) || !IsLabel(PortName) || PortName.Length > 15)
            throw new ArgumentException("Namespace, service name and named port must be bounded DNS labels.");
        if (ServiceUid is { Length: 0 or > 128 } || string.IsNullOrWhiteSpace(TokenFile)
            || (CertificateAuthorityFile is not null && string.IsNullOrWhiteSpace(CertificateAuthorityFile))
            || !Enum.IsDefined(AddressFamily))
            throw new ArgumentException("Invalid EndpointSlice identity, credential path or address family.");
        if (ApiServer is null || !ApiServer.IsAbsoluteUri || ApiServer.Scheme != Uri.UriSchemeHttps ||
            ApiServer.Host.Length == 0 || ApiServer.UserInfo.Length != 0 || ApiServer.AbsolutePath != "/" ||
            ApiServer.Query.Length != 0 || ApiServer.Fragment.Length != 0)
            throw new ArgumentException("The Kubernetes API must be a configured HTTPS origin.");
    }

    private static bool IsLabel(string? value) => value is { Length: > 0 and <= 63 } &&
        Regex.IsMatch(value, "\\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\\z", RegexOptions.CultureInvariant);
}
