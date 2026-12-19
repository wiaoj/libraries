using System.Net;
using System.Net.Sockets;
using Wiaoj.Preconditions;

namespace Wiaoj.ServiceDiscovery;

/// <summary>A network host and port, not a physical process identity, URL, or readiness decision.</summary>
public sealed record ServiceEndpoint {
    public string Host { get; }
    public int Port { get; }

    public ServiceEndpoint(string host, int port) {
        Preca.ThrowIfNullOrWhiteSpace(host);
        Preca.ThrowIfOutOfRange(port, 1, IPEndPoint.MaxPort);
        Host = NormalizeHost(host);
        Port = port;
    }

    private static string NormalizeHost(string host) {
        // No DNS lookup. Zone IDs and bracketed URI authority syntax are not portable service hosts.
        if(host.Contains('%') || host.Contains('[') || host.Contains(']'))
            throw InvalidHost();
        if(IPAddress.TryParse(host, out var ip)) {
            string address = ip.ToString();
            if(ip.AddressFamily == AddressFamily.InterNetwork && host != address)
                throw InvalidHost(); // reject integer, octal and shortened IPv4 representations
            return address;
        }

        // Preserve the final DNS root label: "worker" and "worker." can resolve differently.
        bool absolute = host.EndsWith('.');
        string name = absolute ? host[..^1] : host;
        if(name.Length is 0 or > 253 || name.All(c => char.IsAsciiDigit(c) || c == '.') ||
           name.Split('.').Any(label => label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-' ||
                                        label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')))
            throw InvalidHost();
        return host.ToLowerInvariant();

        static ArgumentException InvalidHost() => new("Expected an ASCII DNS hostname or an unscoped IP address.", nameof(host));
    }
}
