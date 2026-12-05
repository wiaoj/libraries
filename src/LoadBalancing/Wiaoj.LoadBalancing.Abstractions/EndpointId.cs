using System.Diagnostics.CodeAnalysis;
using System.Text;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Represents a validated, ordinal-compared identifier for a load-balanced endpoint.</summary>
public readonly record struct EndpointId :
    IEquatable<EndpointId>,
    IComparable<EndpointId>,
    ISpanParsable<EndpointId>,
    ISpanFormattable,
    IUtf8SpanFormattable {

    private readonly string? _value;

    public static EndpointId Empty => default;

    public EndpointId(string value) {
        Preca.ThrowIfNullOrWhiteSpace(value);
        _value = value;
    }

    public string Value => _value ?? string.Empty;

    public bool IsEmpty => string.IsNullOrEmpty(_value);

    public static EndpointId From(string value) {
        return new(value);
    }


    public bool Equals(EndpointId other) {
        return string.Equals(_value, other._value, StringComparison.Ordinal);
    }

    public override int GetHashCode() {
        return _value is null ? 0 : StringComparer.Ordinal.GetHashCode(_value);
    }

    public int CompareTo(EndpointId other) {
        return string.CompareOrdinal(_value, other._value);
    }

    public override string ToString() {
        return Value;
    }

    public bool TryFormat(Span<char> destination, out int charsWritten) {
        string value = Value;
        if(value.Length > destination.Length) {
            charsWritten = 0;
            return false;
        }

        value.CopyTo(destination);
        charsWritten = value.Length;
        return true;
    }

    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) {
        return Encoding.UTF8.TryGetBytes(Value.AsSpan(), utf8Destination, out bytesWritten);
    }

    public static EndpointId Parse(string value) {
        return new(value);
    }

    public static EndpointId Parse(ReadOnlySpan<char> value) {
        Preca.ThrowIfEmptyOrWhiteSpace(value);
        return new EndpointId(value.ToString());
    }

    public static bool TryParse([NotNullWhen(true)] string? value, out EndpointId result) {
        if(string.IsNullOrWhiteSpace(value)) {
            result = Empty;
            return false;
        }

        result = new EndpointId(value);
        return true;
    }

    public static bool TryParse(ReadOnlySpan<char> value, out EndpointId result) {
        if(value.IsWhiteSpace()) {
            result = Empty;
            return false;
        }

        result = new EndpointId(value.ToString());
        return true;
    }

    string IFormattable.ToString(string? format, IFormatProvider? formatProvider) {
        return Value;
    }

    bool ISpanFormattable.TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        return TryFormat(destination, out charsWritten);
    }

    bool IUtf8SpanFormattable.TryFormat(Span<byte> utf8Destination,
                                        out int bytesWritten,
                                        ReadOnlySpan<char> format,
                                        IFormatProvider? provider) {
        return TryFormat(utf8Destination, out bytesWritten);
    }

    static EndpointId IParsable<EndpointId>.Parse(string s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool IParsable<EndpointId>.TryParse(
        [NotNullWhen(true)] string? s,
        IFormatProvider? provider,
        out EndpointId result) {
        return TryParse(s, out result);
    }

    static EndpointId ISpanParsable<EndpointId>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool ISpanParsable<EndpointId>.TryParse(
        ReadOnlySpan<char> s,
        IFormatProvider? provider,
        out EndpointId result) {
        return TryParse(s, out result);
    }
}