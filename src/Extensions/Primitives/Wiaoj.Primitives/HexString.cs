using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;
using Wiaoj.Primitives.Cryptography.Hashing;
using Wiaoj.Primitives.JsonConverters;

namespace Wiaoj.Primitives;
/// <summary>
/// Represents a string containing only hexadecimal characters ([0-9a-fA-F]).
/// </summary>
/// <remarks>
/// This value object fights "primitive obsession" by ensuring that any instance of <see cref="HexString"/>
/// holds a structurally valid hexadecimal string. The implementation uses .NET 8's <see cref="SearchValues{T}"/> 
/// for vectorized (SIMD) validation and high-performance parsing.
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[JsonConverter(typeof(HexStringJsonConverter))]
public readonly record struct HexString :
    IEquatable<HexString>,
    IComparable<HexString>,
    IComparable,
    ISpanParsable<HexString>,
    IUtf8SpanParsable<HexString>,
    ISpanFormattable,
    IUtf8SpanFormattable,
    IFormattable,
    IComparisonOperators<HexString, HexString, bool> {

    // Optimized search sets for validation and case checking.
    private static readonly SearchValues<char> HexChars = SearchValues.Create("0123456789abcdefABCDEF");
    private static readonly SearchValues<byte> HexBytes = SearchValues.Create("0123456789abcdefABCDEF"u8);
    private static readonly SearchValues<char> LowerHexLetters = SearchValues.Create("abcdef");
    private static readonly SearchValues<char> UpperHexLetters = SearchValues.Create("ABCDEF");

    private readonly string _value;

    /// <summary>
    /// Represents an empty hexadecimal string.
    /// </summary>
    public static HexString Empty => default;

    /// <summary>
    /// Gets the underlying hexadecimal string value.
    /// Returns an empty string if the structure was created with its default constructor.
    /// </summary>
    public string Value => this._value ?? string.Empty;

    // The constructor is private to ensure all creation goes through validation factory methods.
    private HexString(string validatedValue) {
        this._value = validatedValue;
    }

    #region Creation 

    /// <summary>
    /// Encodes a span of bytes into a hexadecimal string using a high-performance, low-allocation method.
    /// </summary>
    /// <param name="bytes">The raw bytes to encode.</param>
    /// <returns>A new <see cref="HexString"/> instance containing the encoded data.</returns>
    public static HexString FromBytes(ReadOnlySpan<byte> bytes) =>
        bytes.IsEmpty ? Empty : new HexString(Convert.ToHexString(bytes));

    /// <summary>Gets the exact hexadecimal text length for a number of input bytes.</summary>
    public static int GetEncodedLength(int byteCount) {
        Preca.ThrowIfNegative(byteCount);
        return checked(byteCount * 2);
    }

    /// <summary>Gets the maximum decoded byte count for a hexadecimal text length.</summary>
    public static int GetMaxDecodedLength(int encodedLength) {
        Preca.ThrowIfNegative(encodedLength);
        return encodedLength / 2;
    }

    /// <summary>Encodes bytes as uppercase hexadecimal characters in a caller-provided span.</summary>
    /// <remarks>On failure, the count is zero. Source and destination must not overlap.</remarks>
    public static bool TryEncode(ReadOnlySpan<byte> source, Span<char> destination, out int charsWritten) =>
        Convert.TryToHexString(source, destination, out charsWritten);

    /// <summary>Encodes bytes as uppercase hexadecimal UTF-8 text in a caller-provided span.</summary>
    /// <remarks>On failure, the count is zero. Source and destination must not overlap.</remarks>
    public static bool TryEncode(ReadOnlySpan<byte> source, Span<byte> destination, out int bytesWritten) =>
        Convert.TryToHexString(source, destination, out bytesWritten);

    /// <summary>Encodes bytes as lowercase hexadecimal characters in a caller-provided span.</summary>
    /// <remarks>On failure, the count is zero. Source and destination must not overlap.</remarks>
    public static bool TryEncodeLower(ReadOnlySpan<byte> source, Span<char> destination, out int charsWritten) =>
        Convert.TryToHexStringLower(source, destination, out charsWritten);

    /// <summary>Encodes bytes as lowercase hexadecimal UTF-8 text in a caller-provided span.</summary>
    /// <remarks>On failure, the count is zero. Source and destination must not overlap.</remarks>
    public static bool TryEncodeLower(ReadOnlySpan<byte> source, Span<byte> destination, out int bytesWritten) =>
        Convert.TryToHexStringLower(source, destination, out bytesWritten);

    /// <summary>
    /// Encodes a plain UTF-8 string into a HexString.
    /// Example: FromUtf8("hello") -> "68656c6c6f"
    /// </summary>
    /// <param name="text">The text to encode.</param>
    /// <returns>A hex string representing the UTF-8 bytes of the input text.</returns>
    public static HexString FromUtf8(string text) {
        if(string.IsNullOrEmpty(text))
            return Empty;
        return FromBytes(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Encodes a string using the specified encoding into a HexString.
    /// </summary>
    /// <param name="text">The text to encode.</param>
    /// <param name="encoding">The encoding to use.</param>
    /// <returns>A hex string representing the bytes of the input text.</returns>
    public static HexString From(string text, Encoding encoding) {
        if(string.IsNullOrEmpty(text))
            return Empty;
        Preca.ThrowIfNull(encoding);
        return FromBytes(encoding.GetBytes(text));
    }

    /// <summary>
    /// Encodes a span of bytes into a lowercase hexadecimal string using a high-performance, low-allocation method.
    /// </summary>
    /// <param name="bytes">The raw bytes to encode.</param>
    /// <returns>A new <see cref="HexString"/> instance containing the lowercase encoded data.</returns>
    public static HexString FromBytesLower(ReadOnlySpan<byte> bytes) =>
        bytes.IsEmpty ? Empty : new HexString(Convert.ToHexStringLower(bytes));

    /// <summary>
    /// Encodes a plain UTF-8 string into a lowercase HexString.
    /// Example: FromUtf8Lower("hello") -> "68656c6c6f"
    /// </summary>
    /// <param name="text">The text to encode.</param>
    /// <returns>A lowercase hex string representing the UTF-8 bytes of the input text.</returns>
    public static HexString FromUtf8Lower(string text) {
        if(string.IsNullOrEmpty(text))
            return Empty;
        return FromBytesLower(Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Encodes a string using the specified encoding into a lowercase HexString.
    /// </summary>
    /// <param name="text">The text to encode.</param>
    /// <param name="encoding">The encoding to use.</param>
    /// <returns>A lowercase hex string representing the bytes of the input text.</returns>
    public static HexString FromLower(string text, Encoding encoding) {
        if(string.IsNullOrEmpty(text))
            return Empty;
        Preca.ThrowIfNull(encoding);
        return FromBytesLower(encoding.GetBytes(text));
    }

    #endregion

    #region Parsing (From Text)

    /// <summary>
    /// Writes the UTF-8 representation of the Hex string to the provided buffer writer.
    /// </summary>
    /// <param name="writer">The buffer writer to write to.</param>
    public void WriteTo(IBufferWriter<byte> writer) {
        if(string.IsNullOrEmpty(this._value))
            return;

        ReadOnlySpan<char> chars = this._value.AsSpan();
        int byteCount = chars.Length;

        Span<byte> buffer = writer.GetSpan(byteCount);
        Encoding.UTF8.GetBytes(chars, buffer);
        writer.Advance(byteCount);
    }

    /// <summary>
    /// Parses a string into a <see cref="HexString"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>A new <see cref="HexString"/> instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="s"/> is null.</exception>
    /// <exception cref="FormatException">The input string is not a valid hexadecimal string.</exception>
    public static HexString Parse(string s) {
        Preca.ThrowIfNull(s);
        if(TryParse(s.AsSpan(), out HexString result))
            return result;
        throw new FormatException("The input string is not a valid hexadecimal string.");
    }

    /// <summary>
    /// Tries to parse a string into a <see cref="HexString"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="HexString"/> if parsing succeeded, or a default value if it failed.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(true)] string? s, out HexString result) {
        if(s is null) {
            result = default;
            return false;
        }
        return TryParse(s.AsSpan(), out result);
    }

    /// <summary>
    /// Parses a character span into a <see cref="HexString"/>.
    /// </summary>
    /// <param name="s">The character span to parse.</param>
    /// <returns>A new <see cref="HexString"/> instance.</returns>
    /// <exception cref="FormatException">The input is not a valid hexadecimal string.</exception>
    public static HexString Parse(ReadOnlySpan<char> s) {
        if(TryParse(s, out HexString result))
            return result;
        throw new FormatException("The input is not a valid hexadecimal string.");
    }

    /// <summary>
    /// Tries to parse a character span into a <see cref="HexString"/>.
    /// </summary>
    /// <param name="s">The character span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="HexString"/> if parsing succeeded, or a default value if it failed.</param>
    /// <returns><see langword="true"/> if <paramref name="s"/> was parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, out HexString result) {
        if(s.Length % 2 != 0) {
            result = default;
            return false;
        }
        if(s.IsEmpty) {
            result = Empty;
            return true;
        }

        if(s.IndexOfAnyExcept(HexChars) >= 0) {
            result = default;
            return false;
        }

        result = new HexString(s.ToString());
        return true;
    }

    /// <summary>
    /// Parses a UTF-8 byte span into a <see cref="HexString"/>.
    /// </summary>
    /// <param name="utf8Text">The UTF-8 byte span to parse.</param>
    /// <returns>A new <see cref="HexString"/> instance.</returns>
    /// <exception cref="FormatException">The input is not a valid hexadecimal string.</exception>
    public static HexString Parse(ReadOnlySpan<byte> utf8Text) {
        if(TryParse(utf8Text, out HexString result))
            return result;
        throw new FormatException("The input is not a valid hexadecimal string.");
    }

    /// <summary>
    /// Tries to parse a UTF-8 byte span into a <see cref="HexString"/>.
    /// </summary>
    /// <param name="utf8Text">The UTF-8 byte span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed <see cref="HexString"/> if parsing succeeded, or a default value if it failed.</param>
    /// <returns><see langword="true"/> if <paramref name="utf8Text"/> was parsed successfully; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out HexString result) {
        if(utf8Text.Length % 2 != 0) {
            result = default;
            return false;
        }
        if(utf8Text.IsEmpty) {
            result = Empty;
            return true;
        }

        if(utf8Text.IndexOfAnyExcept(HexBytes) >= 0) {
            result = default;
            return false;
        }

        result = new HexString(Encoding.UTF8.GetString(utf8Text));
        return true;
    }

    #endregion

    #region Explicit Interface Implementations (IParsable, ISpanParsable, IUtf8SpanParsable, IFormattable, ISpanFormattable, IUtf8SpanFormattable)

    static HexString IParsable<HexString>.Parse(string s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool IParsable<HexString>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out HexString result) {
        return TryParse(s, out result);
    }

    static HexString ISpanParsable<HexString>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool ISpanParsable<HexString>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out HexString result) {
        return TryParse(s, out result);
    }

    static HexString IUtf8SpanParsable<HexString>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) {
        return Parse(utf8Text);
    }

    static bool IUtf8SpanParsable<HexString>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out HexString result) {
        return TryParse(utf8Text, out result);
    }

    string IFormattable.ToString(string? format, IFormatProvider? formatProvider) {
        return ToString(format);
    }

    bool ISpanFormattable.TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        return TryFormat(destination, out charsWritten, format);
    }

    bool IUtf8SpanFormattable.TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        return TryFormat(utf8Destination, out bytesWritten, format);
    }

    #endregion

    #region Decoding (To Bytes)

    /// <summary>
    /// Decodes the hexadecimal string into a newly allocated byte array.
    /// </summary>
    /// <returns>A new byte array containing the decoded data.</returns>
    [SkipLocalsInit]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte[] ToBytes() {
        if(this.Value.Length == 0) {
            return [];
        }
        byte[] bytes = new byte[GetDecodedLength()];
        TryDecode(bytes, out _);
        return bytes;
    }

    /// <summary>
    /// Attempts to decode the hexadecimal string into the provided destination span of bytes.
    /// </summary>
    /// <param name="destination">The buffer to receive the decoded bytes.</param>
    /// <param name="bytesWritten">The number of bytes written to the buffer.</param>
    /// <returns><see langword="true"/> if decoding was successful; otherwise, <see langword="false"/>.</returns>
    public bool TryDecode(Span<byte> destination, out int bytesWritten) =>
        TryDecode(this.Value.AsSpan(), destination, out bytesWritten);

    /// <summary>Decodes hexadecimal characters (either case) into a caller-provided byte span.</summary>
    /// <remarks>On failure, the count is zero and the destination may have changed. Spans must not overlap.</remarks>
    public static bool TryDecode(ReadOnlySpan<char> source, Span<byte> destination, out int bytesWritten) {
        if(Convert.FromHexString(source, destination, out _, out bytesWritten) == OperationStatus.Done) {
            return true;
        }

        bytesWritten = 0;
        return false;
    }

    /// <summary>Decodes hexadecimal UTF-8 text (either case) into a caller-provided byte span.</summary>
    /// <remarks>On failure, the count is zero and the destination may have changed. Spans must not overlap.</remarks>
    public static bool TryDecode(ReadOnlySpan<byte> source, Span<byte> destination, out int bytesWritten) {
        if(Convert.FromHexString(source, destination, out _, out bytesWritten) == OperationStatus.Done) {
            return true;
        }

        bytesWritten = 0;
        return false;
    }

    /// <summary>
    /// Gets the exact number of bytes that the decoded hexadecimal string represents.
    /// </summary>
    /// <returns>The length of the decoded data in bytes.</returns>
    public int GetDecodedLength() {
        return this.Value.Length / 2;
    }

    #endregion

    #region Case Conversion

    /// <summary>
    /// Returns a new HexString with all alphabetic characters converted to uppercase.
    /// </summary>
    /// <returns>
    /// A new <see cref="HexString"/> in uppercase. Returns the current instance if it's already in the correct format.
    /// </returns>
    public HexString ToUpper() {
        if(this.Value.AsSpan().IndexOfAny(LowerHexLetters) < 0) {
            return this;
        }

        return new HexString(string.Create(this.Value.Length, this.Value, (destination, source) => {
            for(int i = 0; i < source.Length; i++) {
                char c = source[i];
                destination[i] = (c is >= 'a' and <= 'f') ? (char)(c - 32) : c;
            }
        }));
    }

    /// <summary>
    /// Returns a new HexString with all alphabetic characters converted to lowercase.
    /// </summary>
    /// <returns>
    /// A new <see cref="HexString"/> in lowercase. Returns the current instance if it's already in the correct format.
    /// </returns>
    public HexString ToLower() {
        if(this.Value.AsSpan().IndexOfAny(UpperHexLetters) < 0) {
            return this;
        }

        return new HexString(string.Create(this.Value.Length, this.Value, (destination, source) => {
            for(int i = 0; i < source.Length; i++) {
                char c = source[i];
                destination[i] = (c is >= 'A' and <= 'F') ? (char)(c + 32) : c;
            }
        }));
    }

    #endregion

    #region Formatting & Zero-Allocation Span Formattable

    /// <summary>
    /// Formats the hexadecimal string using the specified format specifier.
    /// </summary>
    /// <param name="format">
    /// The format specifier. Use <c>"x"</c> or <c>"x2"</c> for lowercase output, or <c>"X"</c> / <c>null</c> for uppercase output.
    /// </param>
    /// <returns>The formatted hexadecimal string.</returns>
    public string ToString(string? format) {
        if(string.IsNullOrEmpty(this._value)) return string.Empty;
        return format is "x" or "X2" or "x2" ? ToLower().Value : this.Value;
    }

    /// <summary>
    /// Attempts to format the hexadecimal string into the destination character span without heap allocations.
    /// </summary>
    /// <param name="destination">The destination character span.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <param name="format">The format span (<c>"x"</c> or <c>"x2"</c> for lowercase, default uppercase).</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format = default) {
        ReadOnlySpan<char> src = this.Value.AsSpan();
        if(destination.Length < src.Length) {
            charsWritten = 0;
            return false;
        }

        bool toLower = format.Equals("x", StringComparison.Ordinal) || format.Equals("x2", StringComparison.OrdinalIgnoreCase);

        if(toLower) {
            for(int i = 0; i < src.Length; i++) {
                char c = src[i];
                destination[i] = (c is >= 'A' and <= 'F') ? (char)(c + 32) : c;
            }
        }
        else {
            src.CopyTo(destination);
        }

        charsWritten = src.Length;
        return true;
    }

    /// <summary>
    /// Attempts to format the hexadecimal string as uppercase into the destination character span.
    /// </summary>
    /// <param name="destination">The destination character span.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        return TryFormat(destination, out charsWritten, default);
    }

    /// <summary>
    /// Attempts to format the hexadecimal string into the destination UTF-8 byte span without heap allocations.
    /// </summary>
    /// <param name="utf8Destination">The destination byte span.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written.</param>
    /// <param name="format">The format span (<c>"x"</c> or <c>"x2"</c> for lowercase, default uppercase).</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format = default) {
        ReadOnlySpan<char> src = this.Value.AsSpan();
        if(utf8Destination.Length < src.Length) {
            bytesWritten = 0;
            return false;
        }

        bool toLower = format.Equals("x", StringComparison.Ordinal) || format.Equals("x2", StringComparison.OrdinalIgnoreCase);

        for(int i = 0; i < src.Length; i++) {
            char c = src[i];
            char targetChar = (toLower && c is >= 'A' and <= 'F') ? (char)(c + 32) : c;
            utf8Destination[i] = (byte)targetChar;
        }

        bytesWritten = src.Length;
        return true;
    }

    /// <summary>
    /// Attempts to format the hexadecimal string as uppercase into the destination UTF-8 byte span.
    /// </summary>
    /// <param name="utf8Destination">The destination byte span.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) {
        return TryFormat(utf8Destination, out bytesWritten, default);
    }

    #endregion

    #region Comparison & Ordering

    /// <summary>
    /// Compares the current instance with another <see cref="HexString"/> using ordinal comparison.
    /// </summary>
    /// <param name="other">The other <see cref="HexString"/> to compare.</param>
    /// <returns>A value that indicates the relative order of the objects being compared.</returns>
    public int CompareTo(HexString other) {
        return string.Compare(this.Value, other.Value, StringComparison.Ordinal);
    }

    /// <summary>
    /// Compares the current instance with another object.
    /// </summary>
    /// <param name="obj">The object to compare.</param>
    /// <returns>A value that indicates the relative order of the objects being compared.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="obj"/> is not a <see cref="HexString"/>.</exception>
    public int CompareTo(object? obj) {
        if(obj is null) return 1;
        if(obj is HexString other) return CompareTo(other);
        throw new ArgumentException($"Object must be of type {nameof(HexString)}", nameof(obj));
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThan(TSelf, TOther)" />
    public static bool operator <(HexString left, HexString right) {
        return left.CompareTo(right) < 0;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThanOrEqual(TSelf, TOther)" />
    public static bool operator <=(HexString left, HexString right) {
        return left.CompareTo(right) <= 0;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThan(TSelf, TOther)" />
    public static bool operator >(HexString left, HexString right) {
        return left.CompareTo(right) > 0;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThanOrEqual(TSelf, TOther)" />
    public static bool operator >=(HexString left, HexString right) {
        return left.CompareTo(right) >= 0;
    }

    #endregion

    #region Alternate Comparers (.NET 10 Alternate Lookup)

    /// <summary>
    /// Gets an equality comparer that performs ordinal comparisons on <see cref="HexString"/>
    /// and supports zero-allocation alternate lookups using <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    public static IEqualityComparer<HexString> OrdinalComparer => HexStringOrdinalComparer.Instance;

    /// <summary>
    /// Gets an equality comparer that performs case-insensitive ordinal comparisons on <see cref="HexString"/>
    /// and supports zero-allocation alternate lookups using <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    public static IEqualityComparer<HexString> OrdinalIgnoreCaseComparer => HexStringOrdinalIgnoreCaseComparer.Instance;

    private sealed class HexStringOrdinalComparer : IEqualityComparer<HexString>, IAlternateEqualityComparer<ReadOnlySpan<char>, HexString> {
        public static HexStringOrdinalComparer Instance { get; } = new();

        public bool Equals(HexString x, HexString y) {
            return string.Equals(x.Value, y.Value, StringComparison.Ordinal);
        }

        public int GetHashCode(HexString obj) {
            return string.GetHashCode(obj.Value.AsSpan(), StringComparison.Ordinal);
        }

        public bool Equals(ReadOnlySpan<char> alternate, HexString other) {
            return alternate.SequenceEqual(other.Value.AsSpan());
        }

        public int GetHashCode(ReadOnlySpan<char> alternate) {
            return string.GetHashCode(alternate, StringComparison.Ordinal);
        }

        public HexString Create(ReadOnlySpan<char> alternate) {
            return HexString.Parse(alternate);
        }
    }

    private sealed class HexStringOrdinalIgnoreCaseComparer : IEqualityComparer<HexString>, IAlternateEqualityComparer<ReadOnlySpan<char>, HexString> {
        public static HexStringOrdinalIgnoreCaseComparer Instance { get; } = new();

        public bool Equals(HexString x, HexString y) {
            return string.Equals(x.Value, y.Value, StringComparison.OrdinalIgnoreCase);
        }

        public int GetHashCode(HexString obj) {
            return string.GetHashCode(obj.Value.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        public bool Equals(ReadOnlySpan<char> alternate, HexString other) {
            return MemoryExtensions.Equals(alternate, other.Value.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        public int GetHashCode(ReadOnlySpan<char> alternate) {
            return string.GetHashCode(alternate, StringComparison.OrdinalIgnoreCase);
        }

        public HexString Create(ReadOnlySpan<char> alternate) {
            return HexString.Parse(alternate);
        }
    }

    #endregion

    #region Helpers, Formatting, Equality & Operators

    /// <inheritdoc/>
    public bool Equals(HexString other) {
        return string.Equals(this.Value, other.Value, StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    public override int GetHashCode() => string.GetHashCode(this.Value.AsSpan(), StringComparison.Ordinal);

    /// <inheritdoc/>
    public override string ToString() {
        return this.Value;
    }

    /// <summary>
    /// Converts the hex string back to a <see cref="Sha256Hash"/>.
    /// </summary>
    public Sha256Hash ToSha256Hash() {
        return Sha256Hash.From(this);
    }

    /// <summary>
    /// Implicitly converts a <see cref="HexString"/> to its underlying <see cref="string"/> value.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator string(HexString s) {
        return s.Value;
    }

    /// <summary>
    /// Implicitly converts a <see cref="HexString"/> to a <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator ReadOnlySpan<char>(HexString s) {
        return s.Value.AsSpan();
    }

    /// <summary>
    /// Explicitly converts a string to a <see cref="HexString"/>.
    /// </summary>
    /// <exception cref="FormatException">The provided string is not in a valid hexadecimal format.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator HexString(string s) {
        return Parse(s);
    }


    #endregion
}