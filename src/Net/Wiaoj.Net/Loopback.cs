using System.Net;

namespace Wiaoj.Net;

/// <summary>Checks local host literals and directly loopback addresses without DNS or tunnel interpretation.</summary>
public static class Loopback {
    /// <summary>Accepts localhost and direct IPv4/IPv6 loopback literals; not URLs, host-port pairs or DNS aliases.</summary>
    public static bool IsHostLiteral(string? host) {
        if(string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        if(string.IsNullOrEmpty(host))
            return false;

        ReadOnlySpan<char> literal = host.AsSpan();
        bool bracketed = literal[0] == '[' && literal[^1] == ']';
        if(bracketed)
            literal = literal[1..^1];

        foreach(char c in literal) {
            if(!char.IsAsciiHexDigit(c) && c is not (':' or '.'))
                return false;
        }

        if(!IPAddress.TryParse(literal, out IPAddress? address))
            return false;

        if(address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && (bracketed || !literal.SequenceEqual(address.ToString())))
            return false;

        return IsDirectAddress(address);
    }

    /// <summary>Recognizes IPv4 loopback and IPv6 ::1, normalizing IPv4-mapped IPv6 only.</summary>
    public static bool IsDirectAddress(IPAddress? address) {
        if(address is null)
            return false;

        return IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);
    }
}
