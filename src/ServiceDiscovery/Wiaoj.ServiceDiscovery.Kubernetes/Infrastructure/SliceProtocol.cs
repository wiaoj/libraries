using Wiaoj.Net;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Wiaoj.ServiceDiscovery.Kubernetes;

internal static class SliceProtocol {
    internal const string ServiceLabel = "kubernetes.io/service-name";
    internal const int PageLimit = 50;
    internal const int MaxSlices = 256;
    internal const int MaxEndpoints = 16_384;
    internal const int MaxPageBytes = 4 * 1024 * 1024;
    internal const int MaxWatchEventBytes = 1024 * 1024;
    internal const int MaxWatchEvents = 4_096;
    internal const int WatchServerSeconds = 20;

    internal static string ScopePath(KubernetesEndpointSliceOptions options) =>
        $"/apis/discovery.k8s.io/v1/namespaces/{options.Namespace}/endpointslices?labelSelector=" +
        Uri.EscapeDataString($"{ServiceLabel}={options.ServiceName}");

    internal static string ListPath(string scope, string? continuation) =>
        scope + "&limit=" + PageLimit.ToString(CultureInfo.InvariantCulture) +
        (continuation is null ? "" : "&continue=" + Uri.EscapeDataString(continuation));

    internal static string WatchPath(string scope, string revision) =>
        scope + "&watch=true&allowWatchBookmarks=true&timeoutSeconds=" +
        WatchServerSeconds.ToString(CultureInfo.InvariantCulture) + "&resourceVersion=" + Uri.EscapeDataString(revision);

    internal static string RequireText(JsonElement document, string property, int max = 1024) {
        string? value = OptionalText(document, property, max);
        return !string.IsNullOrWhiteSpace(value) ? value : throw new InvalidDataException("Invalid Kubernetes metadata.");
    }

    internal static string? OptionalText(JsonElement document, string property, int max = 1024) {
        if (!document.TryGetProperty(property, out JsonElement value) || value.ValueKind is JsonValueKind.Null)
            return null;
        string? text = value.GetString();
        return text is { Length: var length } && length <= max ? text :
            throw new InvalidDataException("Kubernetes metadata exceeds its size limit.");
    }

    internal static string Revision(JsonElement metadata) => RequireText(metadata, "resourceVersion");
    internal static string Uid(JsonElement metadata) => RequireText(metadata, "uid", 128);

    internal static ServiceEndpoint[] ReadSlice(JsonElement slice, KubernetesEndpointSliceOptions options) {
        JsonElement metadata = slice.GetProperty("metadata");
        if (RequireText(metadata, "namespace", 63) != options.Namespace ||
            !metadata.TryGetProperty("labels", out JsonElement labels) ||
            OptionalText(labels, ServiceLabel, 63) != options.ServiceName)
            return [];
        if (metadata.TryGetProperty("deletionTimestamp", out JsonElement deletion) && deletion.ValueKind != JsonValueKind.Null)
            return [];
        if (options.ServiceUid is { } uid &&
            (!metadata.TryGetProperty("ownerReferences", out JsonElement owners) ||
                !owners.EnumerateArray().Any(owner =>
                    OptionalText(owner, "apiVersion") == "v1" &&
                    OptionalText(owner, "kind") == "Service" &&
                    OptionalText(owner, "name", 63) == options.ServiceName &&
                    OptionalText(owner, "uid", 128) == uid)))
            return [];

        AddressFamily family = RequireText(slice, "addressType", 16) switch {
            "IPv4" => AddressFamily.InterNetwork,
            "IPv6" => AddressFamily.InterNetworkV6,
            _ => AddressFamily.Unknown
        };
        if (family == AddressFamily.Unknown ||
            (options.AddressFamily == EndpointAddressFamily.IPv4 && family != AddressFamily.InterNetwork) ||
            (options.AddressFamily == EndpointAddressFamily.IPv6 && family != AddressFamily.InterNetworkV6))
            return [];

        int? number = null;
        if (!slice.TryGetProperty("ports", out JsonElement ports) || ports.ValueKind == JsonValueKind.Null)
            return [];
        foreach (JsonElement port in ports.EnumerateArray()) {
            if (OptionalText(port, "name", 63) != options.PortName || OptionalText(port, "protocol") is not (null or "TCP") ||
                !port.TryGetProperty("port", out JsonElement raw) || raw.ValueKind != JsonValueKind.Number ||
                !raw.TryGetInt32(out int candidate) || candidate is < 1 or > 65535)
                continue;
            if (number is not null && number != candidate)
                return [];
            number = candidate;
        }

        if (number is not int endpointPort)
            return [];
        HashSet<ServiceEndpoint> endpoints = [];
        foreach (JsonElement endpoint in slice.GetProperty("endpoints").EnumerateArray()) {
            if (!endpoint.TryGetProperty("conditions", out JsonElement conditions) ||
                !HasTrue(conditions, "ready") || HasTrue(conditions, "terminating"))
                continue;
            foreach (JsonElement address in endpoint.GetProperty("addresses").EnumerateArray()) {
                if (address.GetString() is { Length: > 0 and <= 64 } literal &&
                    !literal.Contains('%') && IPAddress.TryParse(literal, out IPAddress? ip) && ip.AddressFamily == family &&
                    (family == AddressFamily.InterNetwork ? IsDottedQuad(literal) : ip.ScopeId == 0 && !ip.IsIPv4MappedToIPv6) &&
                    IsEligibleUnicast(ip, options)) {
                    endpoints.Add(new ServiceEndpoint(ip.ToString(), endpointPort));
                    if (endpoints.Count > MaxEndpoints)
                        throw new InvalidDataException("Kubernetes endpoint limit exceeded.");
                }
            }
        }
        return endpoints.ToArray();
    }

    private static bool HasTrue(JsonElement document, string property) =>
        document.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    private static bool IsEligibleUnicast(IPAddress ip, KubernetesEndpointSliceOptions options) =>
        // A Pod CIDR is a rule about the actual network, not an IPv4 address encoded into IPv6.
        (ip.AddressFamily == AddressFamily.InterNetwork || !IPAddressClassifier.TryGetIPv4(ip, out _)) &&
        (IPAddressClassifier.Classify(ip) is IPAddressScope.Public or IPAddressScope.Private or IPAddressScope.CarrierGradeNat) &&
        (options.AllowedPodNetworks.IsEmpty || options.AllowedPodNetworks.Any(network => network.Contains(ip)));

    private static bool IsDottedQuad(string value) {
        string[] octets = value.Split('.');
        return octets.Length == 4 && octets.All(static octet =>
            octet.Length is > 0 and <= 3 && (octet.Length == 1 || octet[0] != '0') &&
            byte.TryParse(octet, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }
}
