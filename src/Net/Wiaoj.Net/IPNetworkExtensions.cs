using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace Wiaoj.Net;

/// <summary>Set arithmetic on canonical IPv4 and IPv6 CIDR blocks, independent of outbound policy.</summary>
/// <remarks>Address families are distinct. IPv4-mapped addresses are IPv6 here, not aliases for IPv4.</remarks>
public static class IPNetworkExtensions {
    /// <summary>Returns whether <paramref name="network"/> contains all addresses in <paramref name="other"/>.</summary>
    public static bool ContainsNetwork(this IPNetwork network, IPNetwork other) {
        AddressFamily family = network.BaseAddress.AddressFamily;
        return family == other.BaseAddress.AddressFamily && network.PrefixLength <= other.PrefixLength
            && IPAddressArithmetic.PrefixOf(IPAddressArithmetic.Read(other.BaseAddress), family, network.PrefixLength)
                == IPAddressArithmetic.Read(network.BaseAddress);
    }

    /// <summary>Returns whether the two networks share at least one address in the same address family.</summary>
    public static bool Overlaps(this IPNetwork network, IPNetwork other) {
        return network.ContainsNetwork(other) || other.ContainsNetwork(network);
    }

    /// <summary>Returns the exact intersection, which is the narrower network when two CIDRs overlap.</summary>
    public static bool TryIntersect(this IPNetwork network, IPNetwork other, out IPNetwork intersection) {
        if(network.ContainsNetwork(other)) {
            intersection = other;
            return true;
        }

        if(other.ContainsNetwork(network)) {
            intersection = network;
            return true;
        }

        intersection = default;
        return false;
    }

    /// <summary>Returns a single CIDR only when it represents the exact union of both networks.</summary>
    /// <remarks>Equal, nested, and sibling networks can be joined. Gaps and unequal adjacent blocks cannot.</remarks>
    public static bool TryAggregate(this IPNetwork network, IPNetwork other, out IPNetwork aggregate) {
        if(network.ContainsNetwork(other)) {
            aggregate = network;
            return true;
        }

        if(other.ContainsNetwork(network)) {
            aggregate = other;
            return true;
        }

        AddressFamily family = network.BaseAddress.AddressFamily;
        if(family == other.BaseAddress.AddressFamily && network.PrefixLength > 0 && network.PrefixLength == other.PrefixLength) {
            int parentLength = network.PrefixLength - 1;
            UInt128 first = IPAddressArithmetic.PrefixOf(IPAddressArithmetic.Read(network.BaseAddress), family, parentLength);
            UInt128 second = IPAddressArithmetic.PrefixOf(IPAddressArithmetic.Read(other.BaseAddress), family, parentLength);
            if(first == second) {
                aggregate = new IPNetwork(IPAddressArithmetic.Write(first, family), parentLength);
                return true;
            }
        }

        aggregate = default;
        return false;
    }

    /// <summary>Splits a network into its two adjacent, equal-sized child networks in ascending order.</summary>
    /// <returns><see langword="false"/> for a single-address network.</returns>
    public static bool TrySplit(this IPNetwork network, out IPNetwork lower, out IPNetwork upper) {
        IPAddress baseAddress = network.BaseAddress;
        AddressFamily family = baseAddress.AddressFamily;
        int width = IPAddressArithmetic.Width(family);
        if(network.PrefixLength == width) {
            lower = default;
            upper = default;
            return false;
        }

        int childLength = network.PrefixLength + 1;
        UInt128 second = IPAddressArithmetic.Read(baseAddress) | (UInt128.One << (width - childLength));
        lower = new IPNetwork(baseAddress, childLength);
        upper = new IPNetwork(IPAddressArithmetic.Write(second, family), childLength);
        return true;
    }
}

/// <summary>Unsigned, big-endian arithmetic. IPv4 occupies the low 32 bits and IPv6 uses all 128.</summary>
internal static class IPAddressArithmetic {
    internal static int Width(AddressFamily family) {
        return family == AddressFamily.InterNetwork ? 32 : 128;
    }

    internal static UInt128 PrefixOf(UInt128 value, AddressFamily family, int prefixLength) {
        if(prefixLength == 0) {
            return UInt128.Zero;
        }

        int hostBits = Width(family) - prefixLength;
        return (value >> hostBits) << hostBits;
    }

    internal static UInt128 Read(IPAddress address) {
        Span<byte> bytes = stackalloc byte[16];
        if(!address.TryWriteBytes(bytes, out int length)) {
            throw new ArgumentException("Expected a 4-byte or 16-byte IP address.", nameof(address));
        }

        return length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt128BigEndian(bytes);
    }

    internal static IPAddress Write(UInt128 value, AddressFamily family) {
        if(family == AddressFamily.InterNetwork) {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)value);
            return new IPAddress(bytes);
        }

        Span<byte> ipv6 = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128BigEndian(ipv6, value);
        return new IPAddress(ipv6);
    }
}
