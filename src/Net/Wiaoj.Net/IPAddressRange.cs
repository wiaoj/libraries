using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using Wiaoj.Preconditions;

namespace Wiaoj.Net;

/// <summary>An inclusive interval of addresses in one IP address family.</summary>
/// <remarks>Addresses are numbers, not host names or scoped interface identifiers. CIDR parsing remains on <see cref="IPNetwork"/>.</remarks>
public sealed record IPAddressRange {
    private readonly UInt128 _start;
    private readonly UInt128 _end;

    private IPAddressRange(UInt128 start, UInt128 end, AddressFamily addressFamily) {
        this._start = start;
        this._end = end;
        this.AddressFamily = addressFamily;
    }

    /// <summary>Gets the family shared by both endpoints.</summary>
    public AddressFamily AddressFamily { get; }

    /// <summary>Gets the lowest address, included in the interval.</summary>
    public IPAddress Start => IPAddressArithmetic.Write(this._start, this.AddressFamily);

    /// <summary>Gets the highest address, included in the interval.</summary>
    public IPAddress End => IPAddressArithmetic.Write(this._end, this.AddressFamily);

    /// <summary>Parses an inclusive range written as <c>start-end</c>, or throws when the value is invalid.</summary>
    public static IPAddressRange Parse(ReadOnlySpan<char> value) {
        return TryParse(value, out IPAddressRange? result)
            ? result
            : throw new FormatException("Expected an ascending IP address range written as start-end in one address family.");
    }

    /// <summary>Tries to parse an inclusive range written as <c>start-end</c>.</summary>
    /// <remarks>IPv4 must be dotted decimal; IPv6 may use compression but not brackets or interface zones.</remarks>
    public static bool TryParse(ReadOnlySpan<char> value, [NotNullWhen(true)] out IPAddressRange? range) {
        range = null;
        int separator = value.IndexOf('-');
        if(separator < 0 || !TryParseAddress(value[..separator].Trim(), out IPAddress? first)
            || !TryParseAddress(value[(separator + 1)..].Trim(), out IPAddress? last)
            || first.AddressFamily != last.AddressFamily) {
            return false;
        }

        UInt128 start = IPAddressArithmetic.Read(first);
        UInt128 end = IPAddressArithmetic.Read(last);
        if(start > end) {
            return false;
        }

        range = new IPAddressRange(start, end, first.AddressFamily);
        return true;
    }

    /// <summary>Returns whether the unscoped address is in this interval and has the same address family.</summary>
    public bool Contains(IPAddress address) {
        Preca.ThrowIfNull(address);
        if(address.AddressFamily != this.AddressFamily || (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)) {
            return false;
        }

        UInt128 value = IPAddressArithmetic.Read(address);
        return this._start <= value && value <= this._end;
    }

    /// <summary>Returns the exact intersection of two ranges, if it is nonempty.</summary>
    public bool TryIntersect(IPAddressRange other, [NotNullWhen(true)] out IPAddressRange? intersection) {
        Preca.ThrowIfNull(other);
        if(this.AddressFamily == other.AddressFamily) {
            UInt128 start = UInt128.Max(this._start, other._start);
            UInt128 end = UInt128.Min(this._end, other._end);
            if(start <= end) {
                intersection = new IPAddressRange(start, end, this.AddressFamily);
                return true;
            }
        }

        intersection = null;
        return false;
    }

    /// <summary>Returns the inclusive interval written as <c>start-end</c>.</summary>
    public override string ToString() {
        return $"{this.Start}-{this.End}";
    }

    private static bool TryParseAddress(ReadOnlySpan<char> text, [NotNullWhen(true)] out IPAddress? address) {
        if(text.IndexOfAny('%', '[', ']') >= 0 || !IPAddress.TryParse(text, out address)) {
            address = null;
            return false;
        }

        if(address.AddressFamily == AddressFamily.InterNetwork) {
            Span<char> formatted = stackalloc char[15];
            if(!address.TryFormat(formatted, out int length) || !text.SequenceEqual(formatted[..length])) {
                address = null;
                return false;
            }
        }

        return true;
    }
}
