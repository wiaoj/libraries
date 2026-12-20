using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;

namespace Wiaoj.Net;

/// <summary>Canonical text parsing for <see cref="IPAddress"/>.</summary>
/// <remarks>
/// Canonical means the spelling <see cref="IPAddress.ToString"/> produces: dotted-quad IPv4 and compressed IPv6.
/// IPv4 written any other way (integer, octal, shortened, leading zeros) is rejected instead of being reinterpreted,
/// and zone IDs and bracketed URI authority syntax are not accepted. Text that is not an IP address returns
/// <see langword="false"/> so the caller can apply its own DNS rules.
/// </remarks>
public static class IPAddressExtensions {
    extension(IPAddress) {
        /// <summary>Parses <paramref name="text"/> when it is a canonical, unscoped IP address.</summary>
        /// <param name="text">Candidate text. A DNS name is not parsed here and yields <see langword="false"/>.</param>
        /// <param name="address">The parsed address when the method returns <see langword="true"/>.</param>
        /// <returns><see langword="true"/> when the text is a canonical, unscoped IPv4 or IPv6 address.</returns>
        public static bool TryParseCanonical(string? text, [NotNullWhen(true)] out IPAddress? address) {
            address = null;
            if(string.IsNullOrEmpty(text))
                return false;

            // Zone IDs and bracketed URI authority syntax are not portable host text.
            if(text.Contains('%') || text.Contains('[') || text.Contains(']'))
                return false;

            if(!IPAddress.TryParse(text, out IPAddress? parsed))
                return false;

            // IPv6 has unambiguous non-canonical spellings, so it is canonicalized. IPv4 does not:
            // integer, octal and shortened forms silently mean a different address.
            if(parsed.AddressFamily == AddressFamily.InterNetwork && text != parsed.ToString())
                return false;

            address = parsed;
            return true;
        }
    }
}
