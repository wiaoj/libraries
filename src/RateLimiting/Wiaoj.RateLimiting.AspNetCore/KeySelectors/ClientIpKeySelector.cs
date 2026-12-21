using Microsoft.AspNetCore.Http;
using System.Net;
using System.Net.Sockets;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting.AspNetCore;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Extracts a rate limiting key based on the client's IP address.
/// </summary>
public sealed class ClientIpKeySelector : IRateLimitKeySelector<HttpContext> {
    private readonly string _prefix;
    private readonly bool _groupIpv6By64;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClientIpKeySelector"/> class with the default <c>"ip:"</c> prefix.
    /// </summary>
    public ClientIpKeySelector()
        : this("ip:") { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ClientIpKeySelector"/> class with a custom prefix.
    /// </summary>
    /// <param name="prefix">The key prefix for scope isolation.</param>
    public ClientIpKeySelector(string prefix)
        : this(prefix, groupIpv6By64: false) { }

    /// <summary>Creates an IP key selector with optional IPv6 /64 grouping.</summary>
    /// <param name="prefix">The namespace for these keys.</param>
    /// <param name="groupIpv6By64">Groups native IPv6 addresses and normalizes mapped IPv4 when true.</param>
    public ClientIpKeySelector(string prefix, bool groupIpv6By64) {
        Preca.ThrowIfNull(prefix);
        this._prefix = prefix;
        this._groupIpv6By64 = groupIpv6By64;
    }

    /// <inheritdoc/>
    public string GetKey(HttpContext context) {
        Preca.ThrowIfNull(context);

        IPAddress? ip = context.Connection.RemoteIpAddress;
        if(ip is null) {
            return string.Concat(this._prefix, "unknown_ip");
        }

        if(this._groupIpv6By64) {
            if(ip.IsIPv4MappedToIPv6) {
                ip = ip.MapToIPv4();
            }
            else if(ip.AddressFamily == AddressFamily.InterNetworkV6) {
                Span<byte> bytes = stackalloc byte[16];
                _ = ip.TryWriteBytes(bytes, out _);
                bytes[8..].Clear();
                return string.Concat(this._prefix, new IPAddress(bytes).ToString(), "/64");
            }
        }

        Span<char> ipBuffer = stackalloc char[48];
        if(ip.TryFormat(ipBuffer, out int charsWritten)) {
            ReadOnlySpan<char> formattedIp = ipBuffer[..charsWritten];
            return string.Create(this._prefix.Length + charsWritten, (this._prefix, formattedIp.ToString()), static (span, state) => {
                state._prefix.AsSpan().CopyTo(span);
                state.Item2.AsSpan().CopyTo(span[state._prefix.Length..]);
            });
        }

        return string.Concat(this._prefix, ip.ToString());
    }
}