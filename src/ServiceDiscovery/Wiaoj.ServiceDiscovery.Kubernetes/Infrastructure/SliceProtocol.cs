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

    internal static ServiceEndpoint[] ReadSlice(JsonElement slice, KubernetesEndpointSliceOptions options) =>
        ReadSlice(slice, options, validatingDeletion: false, out _);

    internal static bool ValidateDeletionScope(JsonElement slice, KubernetesEndpointSliceOptions options) {
        // Metadata-only tombstones remove their UID but are not proof of current scope membership.
        if (!slice.GetProperty("metadata").TryGetProperty("namespace", out _))
            return false;
        _ = ReadSlice(slice, options, validatingDeletion: true, out bool recognized);
        return recognized;
    }

    private static ServiceEndpoint[] ReadSlice(JsonElement slice, KubernetesEndpointSliceOptions options,
        bool validatingDeletion, out bool recognized) {
        recognized = false;
        JsonElement metadata = slice.GetProperty("metadata");
        if (RequireText(metadata, "namespace", 63) != options.Namespace ||
            !metadata.TryGetProperty("labels", out JsonElement labels) || labels.ValueKind == JsonValueKind.Null ||
            OptionalText(labels, ServiceLabel, 63) != options.ServiceName)
            return [];
        if (OptionalText(metadata, "deletionTimestamp") is not null && !validatingDeletion)
            return [];
        if (options.ServiceUid is { } uid &&
            (!metadata.TryGetProperty("ownerReferences", out JsonElement owners) || owners.ValueKind == JsonValueKind.Null ||
                !owners.EnumerateArray().Any(owner =>
                    OptionalText(owner, "apiVersion") == "v1" &&
                    OptionalText(owner, "kind") == "Service" &&
                    OptionalText(owner, "name", 63) == options.ServiceName &&
                    OptionalText(owner, "uid", 128) == uid)))
            return [];

        recognized = true;
        AddressFamily family = RequireText(slice, "addressType", 16) switch {
            "IPv4" => AddressFamily.InterNetwork,
            "IPv6" => AddressFamily.InterNetworkV6,
            "FQDN" => AddressFamily.Unknown,
            _ => throw new InvalidDataException("Invalid EndpointSlice address type.")
        };
        bool familyAllowed = family != AddressFamily.Unknown &&
            (options.AddressFamily != EndpointAddressFamily.IPv4 || family == AddressFamily.InterNetwork) &&
            (options.AddressFamily != EndpointAddressFamily.IPv6 || family == AddressFamily.InterNetworkV6);

        JsonElement endpointsJson = slice.GetProperty("endpoints");
        // Protobuf-backed API storage can round-trip a zero-length required repeated field as JSON null.
        if (endpointsJson.ValueKind == JsonValueKind.Null)
            return [];
        if (endpointsJson.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("EndpointSlice endpoints must be an array.");

        int? number = null;
        bool ambiguousPort = false;
        if (slice.TryGetProperty("ports", out JsonElement ports) && ports.ValueKind != JsonValueKind.Null) {
            foreach (JsonElement port in ports.EnumerateArray()) {
                string? name = OptionalText(port, "name", 63);
                string? protocol = OptionalText(port, "protocol", 8);
                if (port.TryGetProperty("port", out JsonElement raw) && raw.ValueKind != JsonValueKind.Null &&
                    (raw.ValueKind != JsonValueKind.Number || !raw.TryGetInt32(out int validPort) || validPort is < 1 or > 65535))
                    throw new InvalidDataException("Invalid EndpointSlice port.");
                if (name != options.PortName || protocol is not (null or "TCP") || raw.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                    continue;
                int candidate = raw.GetInt32();
                if (number is not null && number != candidate)
                    ambiguousPort = true;
                number = candidate;
            }
        }

        HashSet<ServiceEndpoint> endpoints = [];
        foreach (JsonElement endpoint in endpointsJson.EnumerateArray()) {
            JsonElement addresses = endpoint.GetProperty("addresses");
            if (addresses.ValueKind != JsonValueKind.Array || addresses.GetArrayLength() == 0)
                throw new InvalidDataException("EndpointSlice endpoint needs an addresses array.");
            bool ready = false;
            bool terminating = false;
            if (endpoint.TryGetProperty("conditions", out JsonElement conditions) && conditions.ValueKind != JsonValueKind.Null) {
                ready = ReadCondition(conditions, "ready");
                terminating = ReadCondition(conditions, "terminating");
            }
            foreach (JsonElement address in addresses.EnumerateArray()) {
                string? literal = address.GetString();
                if (family == AddressFamily.Unknown) {
                    // FQDN is a distinct Kubernetes wire type, never a selectable IP endpoint.
                    if (!IsFullyQualifiedDnsName(literal))
                        throw new InvalidDataException("Invalid EndpointSlice FQDN field.");
                    continue;
                }
                if (literal is not { Length: > 0 and <= 64 })
                    throw new InvalidDataException("Invalid EndpointSlice IP address field.");
                if (!validatingDeletion && familyAllowed && !ambiguousPort && number is int endpointPort && ready && !terminating &&
                    literal.AsSpan().Trim().Length == literal.Length && !literal.Contains('%') && IPAddress.TryParse(literal, out IPAddress? ip) && ip.AddressFamily == family &&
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

    private static bool ReadCondition(JsonElement document, string property) {
        if (!document.TryGetProperty(property, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
            return false;
        if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new InvalidDataException("Invalid EndpointSlice readiness condition.");
        return value.GetBoolean();
    }

    private static bool IsEligibleUnicast(IPAddress ip, KubernetesEndpointSliceOptions options) =>
        // A Pod CIDR is a rule about the actual network, not an IPv4 address encoded into IPv6.
        (ip.AddressFamily == AddressFamily.InterNetwork || !IPAddressClassifier.TryGetIPv4(ip, out _)) &&
        (IPAddressClassifier.Classify(ip) is IPAddressScope.Public or IPAddressScope.Private or IPAddressScope.CarrierGradeNat) &&
        (options.AllowedPodNetworks.IsEmpty || options.AllowedPodNetworks.Any(network => network.Contains(ip)));

    private static bool IsFullyQualifiedDnsName(string? value) {
        // The optional root dot is not counted toward Kubernetes' 253-byte DNS1123 subdomain cap.
        if (value is not { Length: > 0 and <= 254 })
            return false;
        string name = value.EndsWith('.') ? value[..^1] : value;
        return name.Length <= 253 && name.Contains('.') &&
            name.Split('.').All(KubernetesEndpointSliceOptions.IsLabel);
    }

    private static bool IsDottedQuad(string value) {
        string[] octets = value.Split('.');
        return octets.Length == 4 && octets.All(static octet =>
            octet.Length is > 0 and <= 3 && (octet.Length == 1 || octet[0] != '0') &&
            byte.TryParse(octet, NumberStyles.None, CultureInfo.InvariantCulture, out _));
    }
}
