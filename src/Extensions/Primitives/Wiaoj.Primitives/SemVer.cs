using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Wiaoj.Primitives;

/// <summary>
/// Represents a high-performance, immutable value type that conforms to the Semantic Versioning 2.0.0 specification.
/// </summary>
/// <remarks>
/// This struct alleviates the performance and feature drawbacks of using <see cref="string"/> or <see cref="System.Version"/>.
/// It implements <see cref="ISpanParsable{TSelf}"/> and <see cref="ISpanFormattable"/> for zero-ish GC pressure
/// and supports the full precedence and comparison rules of the SemVer 2.0.0 standard.
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[JsonConverter(typeof(Wiaoj.Primitives.JsonConverters.SemVerJsonConverter))]
public readonly record struct SemVer :
    IComparable<SemVer>,
    IComparable,
    ISpanParsable<SemVer>,
    IUtf8SpanParsable<SemVer>,
    ISpanFormattable,
    IUtf8SpanFormattable,
    IFormattable,
    IComparisonOperators<SemVer, SemVer, bool>,
    IMinMaxValue<SemVer> {

    #region Properties and Constants

    /// <summary>
    /// Gets the major version number, incremented for incompatible API changes.
    /// </summary>
    public int Major { get; }

    /// <summary>
    /// Gets the minor version number, incremented for new, backward-compatible functionality.
    /// </summary>
    public int Minor { get; }

    /// <summary>
    /// Gets the patch version number, incremented for backward-compatible bug fixes.
    /// </summary>
    public int Patch { get; }

    /// <summary>
    /// Gets the pre-release identifier (e.g., "alpha.1").
    /// An empty string indicates that this is a stable release.
    /// </summary>
    public string PreRelease { get; }

    /// <summary>
    /// Gets the build metadata (e.g., "build.20240101").
    /// This information is ignored during precedence comparison.
    /// </summary>
    public string BuildMetadata { get; }

    /// <summary>
    /// Represents the smallest possible version value (0.0.0).
    /// </summary>
    public static SemVer MinVersion { get; } = new(0, 0, 0, string.Empty, string.Empty);

    /// <inheritdoc/>
    static SemVer IMinMaxValue<SemVer>.MinValue => MinVersion;

    /// <inheritdoc/>
    static SemVer IMinMaxValue<SemVer>.MaxValue => throw new NotSupportedException("Semantic versioning has no theoretical upper bound.");

    /// <summary>
    /// Gets a value indicating whether this version is a pre-release.
    /// </summary>
    public bool IsPreRelease => !string.IsNullOrEmpty(this.PreRelease);

    #endregion

    #region Constructors and Factories

    /// <summary>
    /// Initializes a new instance of the <see cref="SemVer"/> struct for a stable release.
    /// </summary>
    public SemVer(int major, int minor, int patch)
        : this(major, minor, patch, string.Empty, string.Empty) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SemVer"/> struct for a pre-release version.
    /// </summary>
    public SemVer(int major, int minor, int patch, string preRelease)
        : this(major, minor, patch, preRelease, string.Empty) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SemVer"/> struct with all components.
    /// </summary>
    public SemVer(int major, int minor, int patch, string preRelease, string buildMetadata) {
        if(major < 0) {
            throw new ArgumentOutOfRangeException(nameof(major), "Major version cannot be negative.");
        }

        if(minor < 0) {
            throw new ArgumentOutOfRangeException(nameof(minor), "Minor version cannot be negative.");
        }

        if(patch < 0) {
            throw new ArgumentOutOfRangeException(nameof(patch), "Patch version cannot be negative.");
        }

        this.Major = major;
        this.Minor = minor;
        this.Patch = patch;
        this.PreRelease = preRelease ?? string.Empty;
        this.BuildMetadata = buildMetadata ?? string.Empty;
    }

    /// <summary>
    /// Creates a <see cref="SemVer"/> instance from a <see cref="System.Version"/> object.
    /// </summary>
    public static SemVer FromVersion(Version version) {
        Preca.ThrowIfNull(version);
        string metadata = version.Revision > -1 ? $"rev.{version.Revision}" : string.Empty;
        return new SemVer(version.Major, version.Minor, version.Build, string.Empty, metadata);
    }

    /// <summary>
    /// Explicitly converts a <see cref="System.Version"/> to a <see cref="SemVer"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator SemVer(Version version) {
        return FromVersion(version);
    }

    #endregion

    #region Parsing

    /// <summary>
    /// Parses a string into a <see cref="SemVer"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>A valid <see cref="SemVer"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="s"/> is null.</exception>
    /// <exception cref="FormatException">Thrown if the input is not a valid semantic version string.</exception>
    public static SemVer Parse(string s) {
        Preca.ThrowIfNull(s);
        return Parse(s.AsSpan());
    }

    /// <summary>
    /// Parses a span of characters into a <see cref="SemVer"/>.
    /// </summary>
    /// <param name="s">The character span to parse.</param>
    /// <returns>A valid <see cref="SemVer"/>.</returns>
    /// <exception cref="FormatException">Thrown if the input is not a valid semantic version string.</exception>
    public static SemVer Parse(ReadOnlySpan<char> s) {
        if(TryParseInternal(s, out SemVer result)) {
            return result;
        }
        throw new FormatException($"'{s}' is not a valid semantic version string.");
    }

    /// <summary>
    /// Parses a UTF-8 byte span into a <see cref="SemVer"/>.
    /// </summary>
    /// <param name="utf8Text">The UTF-8 byte span to parse.</param>
    /// <returns>A valid <see cref="SemVer"/>.</returns>
    /// <exception cref="FormatException">Thrown if the input is not a valid semantic version string.</exception>
    public static SemVer Parse(ReadOnlySpan<byte> utf8Text) {
        if(TryParse(utf8Text, out SemVer result)) {
            return result;
        }
        throw new FormatException("The input is not a valid UTF-8 semantic version sequence.");
    }

    /// <summary>
    /// Tries to parse a string into a <see cref="SemVer"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="result">When this method returns, contains the parsed result if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(true)] string? s, out SemVer result) {
        if(s is null) {
            result = default;
            return false;
        }
        return TryParseInternal(s.AsSpan(), out result);
    }

    /// <summary>
    /// Tries to parse a span of characters into a <see cref="SemVer"/>.
    /// </summary>
    /// <param name="s">The character span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed result if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, out SemVer result) {
        return TryParseInternal(s, out result);
    }

    /// <summary>
    /// Tries to parse a UTF-8 byte span into a <see cref="SemVer"/>.
    /// </summary>
    /// <param name="utf8Text">The UTF-8 byte span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed result if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out SemVer result) {
        if(utf8Text.IsEmpty) {
            result = default;
            return false;
        }

        // SemVer is ASCII
        Span<char> chars = stackalloc char[utf8Text.Length <= 128 ? utf8Text.Length : 128];
        char[]? rented = utf8Text.Length > 128 ? System.Buffers.ArrayPool<char>.Shared.Rent(utf8Text.Length) : null;
        Span<char> buf = rented is not null ? rented.AsSpan(0, utf8Text.Length) : chars;
        try {
            if(System.Text.Encoding.UTF8.GetChars(utf8Text, buf) == utf8Text.Length) {
                return TryParseInternal(buf, out result);
            }
            result = default;
            return false;
        }
        finally {
            if(rented is not null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    #endregion

    #region Explicit Interface Implementations (IParsable, ISpanParsable, IUtf8SpanParsable, IFormattable, ISpanFormattable, IUtf8SpanFormattable)

    static SemVer IParsable<SemVer>.Parse(string s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool IParsable<SemVer>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out SemVer result) {
        return TryParse(s, out result);
    }

    static SemVer ISpanParsable<SemVer>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool ISpanParsable<SemVer>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out SemVer result) {
        return TryParse(s, out result);
    }

    static SemVer IUtf8SpanParsable<SemVer>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) {
        return Parse(utf8Text);
    }

    static bool IUtf8SpanParsable<SemVer>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out SemVer result) {
        return TryParse(utf8Text, out result);
    }

    string IFormattable.ToString(string? format, IFormatProvider? formatProvider) {
        return ToString(format, formatProvider);
    }

    bool ISpanFormattable.TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        return TryFormatInternal(destination, out charsWritten, format);
    }

    bool IUtf8SpanFormattable.TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        return TryFormatUtf8Internal(utf8Destination, out bytesWritten, format);
    }

    #endregion

    // --- Internal Logic ---

    private static bool TryParseInternal(ReadOnlySpan<char> s, out SemVer result) {
        result = default;

        int plusIndex = s.IndexOf('+');
        ReadOnlySpan<char> buildMetadata = default;
        if(plusIndex != -1) {
            buildMetadata = s[(plusIndex + 1)..];
            if(buildMetadata.IsEmpty) {
                return false;
            }

            s = s[..plusIndex];
        }

        int hyphenIndex = s.IndexOf('-');
        ReadOnlySpan<char> preRelease = default;
        if(hyphenIndex != -1) {
            preRelease = s[(hyphenIndex + 1)..];
            if(preRelease.IsEmpty) {
                return false;
            }

            s = s[..hyphenIndex];
        }

        if(!TryParseInt(ref s, '.', out int major) ||
            !TryParseInt(ref s, '.', out int minor) ||
            !TryParseInt(ref s, char.MinValue, out int patch)) {
            return false;
        }

        if(!s.IsEmpty) {
            return false;
        }

        // SemVer 2.0.0 Section 9 (PreRelease disallows leading zeroes in numeric tags) and Section 10
        if(!AreIdentifiersValid(preRelease, allowLeadingZeroes: false) || !AreIdentifiersValid(buildMetadata, allowLeadingZeroes: true)) {
            return false;
        }

        result = new SemVer(major, minor, patch, preRelease.ToString(), buildMetadata.ToString());
        return true;

        static bool TryParseInt(ref ReadOnlySpan<char> span, char separator, out int value) {
            value = 0;
            int separatorIndex = separator == char.MinValue ? span.Length : span.IndexOf(separator);
            if(separatorIndex == -1) {
                return false;
            }

            ReadOnlySpan<char> part = span[..separatorIndex];
            span = separator == char.MinValue ? [] : span[(separatorIndex + 1)..];

            if(part.Length > 1 && part[0] == '0') {
                return false;
            }

            return int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        static bool AreIdentifiersValid(ReadOnlySpan<char> identifiers, bool allowLeadingZeroes) {
            if(identifiers.IsEmpty) {
                return true;
            }

            SpanSplitEnumerator enumerator = new(identifiers, '.');
            while(enumerator.MoveNext()) {
                ReadOnlySpan<char> identifier = enumerator.Current;
                if(identifier.IsEmpty) {
                    return false;
                }

                // Check allowed ASCII characters [0-9A-Za-z-]
                for(int i = 0; i < identifier.Length; i++) {
                    char c = identifier[i];
                    bool isValid = c is >= '0' and <= '9' or
                                   >= 'a' and <= 'z' or
                                   >= 'A' and <= 'Z' or
                                   '-';
                    if(!isValid) {
                        return false;
                    }
                }

                // Reject numeric identifiers with leading zeroes (Section 9)
                if(!allowLeadingZeroes && identifier.Length > 1 && identifier[0] == '0') {
                    bool allDigits = true;
                    for(int i = 1; i < identifier.Length; i++) {
                        if(identifier[i] is < '0' or > '9') {
                            allDigits = false;
                            break;
                        }
                    }
                    if(allDigits) {
                        return false;
                    }
                }
            }
            return true;
        }
    }

    #region Comparison (IComparable, IComparisonOperators)

    /// <inheritdoc/>
    public int CompareTo(SemVer other) {
        int comparison = this.Major.CompareTo(other.Major);
        if(comparison != 0) {
            return comparison;
        }

        comparison = this.Minor.CompareTo(other.Minor);
        if(comparison != 0) {
            return comparison;
        }

        comparison = this.Patch.CompareTo(other.Patch);
        if(comparison != 0) {
            return comparison;
        }

        if(this.IsPreRelease && !other.IsPreRelease) {
            return -1;
        }

        if(!this.IsPreRelease && other.IsPreRelease) {
            return 1;
        }

        if(!this.IsPreRelease && !other.IsPreRelease) {
            return 0;
        }

        ReadOnlySpan<char> thisPreReleaseSpan = this.PreRelease.AsSpan();
        ReadOnlySpan<char> otherPreReleaseSpan = other.PreRelease.AsSpan();

        SpanSplitEnumerator thisEnumerator = new(thisPreReleaseSpan, '.');
        SpanSplitEnumerator otherEnumerator = new(otherPreReleaseSpan, '.');

        while(true) {
            bool thisHasNext = thisEnumerator.MoveNext();
            bool otherHasNext = otherEnumerator.MoveNext();

            if(!thisHasNext && !otherHasNext) {
                return 0; // Both finished, equal.
            }

            if(!thisHasNext) {
                return -1; // This one is shorter, so it has lower precedence.
            }

            if(!otherHasNext) {
                return 1;  // The other one is shorter, so this one has higher precedence.
            }

            ReadOnlySpan<char> thisId = thisEnumerator.Current;
            ReadOnlySpan<char> otherId = otherEnumerator.Current;

            bool thisIsNum = IsNumericIdentifier(thisId);
            bool otherIsNum = IsNumericIdentifier(otherId);

            if(thisIsNum && otherIsNum) {
                comparison = CompareNumericIdentifiers(thisId, otherId);
                if(comparison != 0) {
                    return comparison;
                }
            }
            else {
                if(thisIsNum) {
                    return -1;
                }

                if(otherIsNum) {
                    return 1;
                }

                comparison = thisId.CompareTo(otherId, StringComparison.Ordinal);
                if(comparison != 0) {
                    return comparison;
                }
            }
        }
    }

    private static bool IsNumericIdentifier(ReadOnlySpan<char> identifier) {
        if(identifier.IsEmpty) {
            return false;
        }

        foreach(char c in identifier) {
            if(!char.IsAsciiDigit(c)) {
                return false;
            }
        }

        return true;
    }

    // Numeric pre-release identifiers can exceed Int32; compare by magnitude without parsing.
    private static int CompareNumericIdentifiers(ReadOnlySpan<char> left, ReadOnlySpan<char> right) {
        ReadOnlySpan<char> leftDigits = left.TrimStart('0');
        ReadOnlySpan<char> rightDigits = right.TrimStart('0');

        int lengthComparison = leftDigits.Length.CompareTo(rightDigits.Length);
        return lengthComparison != 0 ? lengthComparison : leftDigits.CompareTo(rightDigits, StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    public int CompareTo(object? obj) {
        if(obj is SemVer other) {
            return CompareTo(other);
        }

        return 1;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThan(TSelf, TOther)" />
    public static bool operator >(SemVer left, SemVer right) {
        return left.CompareTo(right) > 0;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThanOrEqual(TSelf, TOther)" />
    public static bool operator >=(SemVer left, SemVer right) {
        return left.CompareTo(right) >= 0;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThan(TSelf, TOther)" />
    public static bool operator <(SemVer left, SemVer right) {
        return left.CompareTo(right) < 0;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThanOrEqual(TSelf, TOther)" />
    public static bool operator <=(SemVer left, SemVer right) {
        return left.CompareTo(right) <= 0;
    }

    #endregion

    #region Formatting

    /// <inheritdoc/>
    /// <remarks>
    /// Supports: G (Default / Full), f (Full with PreRelease), s (Stable: Major.Minor.Patch), m (Major.Minor), M (Major).
    /// </remarks>
    public override string ToString() {
        return ToString("G", null);
    }

    /// <summary>
    /// Formats the SemVer instance to a string using the specified format.
    /// </summary>
    public string ToString(string? format) {
        return ToString(format, null);
    }

    /// <summary>
    /// Formats the SemVer instance to a string using the specified format and format provider.
    /// </summary>
    public string ToString(string? format, IFormatProvider? formatProvider) {
        ReadOnlySpan<char> fmt = format.AsSpan();
        if(!IsValidFormat(fmt)) {
            throw new FormatException($"Format specifier '{format}' was invalid.");
        }

        Span<char> buffer = stackalloc char[128];
        if(TryFormatInternal(buffer, out int charsWritten, fmt)) {
            return buffer[..charsWritten].ToString();
        }

        char specifier = fmt.IsEmpty ? 'G' : fmt[0];
        int requiredLength = GetRequiredLength(fmt);
        return string.Create(requiredLength, (Value: this, Specifier: specifier), (span, state) => {
            Span<char> fmtSpan = [state.Specifier];
            state.Value.TryFormatInternal(span, out _, fmtSpan);
        });
    }

    /// <summary>
    /// Tries to format the SemVer instance into the destination character span using the default format ("G").
    /// </summary>
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        return TryFormatInternal(destination, out charsWritten, "G".AsSpan());
    }

    /// <summary>
    /// Tries to format the SemVer instance into the destination character span using the specified format.
    /// </summary>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format) {
        return TryFormatInternal(destination, out charsWritten, format);
    }

    /// <summary>
    /// Tries to format the SemVer instance into the destination UTF-8 byte span using the default format ("G").
    /// </summary>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) {
        return TryFormatUtf8Internal(utf8Destination, out bytesWritten, "G".AsSpan());
    }

    /// <summary>
    /// Tries to format the SemVer instance into the destination UTF-8 byte span using the specified format.
    /// </summary>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format) {
        return TryFormatUtf8Internal(utf8Destination, out bytesWritten, format);
    }

    private bool TryFormatUtf8Internal(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format) {
        ReadOnlySpan<char> fmt = format.IsEmpty ? "G".AsSpan() : format;
        if(!IsValidFormat(fmt)) {
            bytesWritten = 0;
            return false;
        }

        int required = GetRequiredLength(fmt);
        if(utf8Destination.Length < required) {
            bytesWritten = 0;
            return false;
        }

        Span<char> charBuf = stackalloc char[required <= 128 ? required : 128];
        char[]? rented = required > 128 ? System.Buffers.ArrayPool<char>.Shared.Rent(required) : null;
        Span<char> buf = rented is not null ? rented.AsSpan(0, required) : charBuf;
        try {
            if(!TryFormatInternal(buf, out int charsWritten, fmt)) {
                bytesWritten = 0;
                return false;
            }
            bytesWritten = System.Text.Encoding.UTF8.GetBytes(buf[..charsWritten], utf8Destination);
            return true;
        }
        finally {
            if(rented is not null) {
                System.Buffers.ArrayPool<char>.Shared.Return(rented);
            }
        }
    }

    #endregion

    #region Alternate Comparers (.NET 10 Alternate Lookup)

    /// <summary>
    /// Gets an equality comparer that performs equality comparisons on <see cref="SemVer"/>
    /// and supports zero-allocation alternate lookups using <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    public static IEqualityComparer<SemVer> OrdinalComparer => SemVerOrdinalComparer.Instance;

    private sealed class SemVerOrdinalComparer : IEqualityComparer<SemVer>, IAlternateEqualityComparer<ReadOnlySpan<char>, SemVer> {
        public static SemVerOrdinalComparer Instance { get; } = new();

        public bool Equals(SemVer x, SemVer y) {
            return x.Equals(y);
        }

        public int GetHashCode(SemVer obj) {
            return obj.GetHashCode();
        }

        public bool Equals(ReadOnlySpan<char> alternate, SemVer other) {
            if(SemVer.TryParse(alternate, out SemVer parsed)) {
                return parsed.Equals(other);
            }
            return false;
        }

        public int GetHashCode(ReadOnlySpan<char> alternate) {
            if(SemVer.TryParse(alternate, out SemVer parsed)) {
                return parsed.GetHashCode();
            }
            return 0;
        }

        public SemVer Create(ReadOnlySpan<char> alternate) {
            return SemVer.Parse(alternate);
        }
    }

    #endregion

    // --- Internal Formatting Logic ---

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidFormat(ReadOnlySpan<char> format) {
        return format.IsEmpty || (format.Length == 1 && format[0] is 'G' or 'f' or 's' or 'm' or 'M');
    }

    private bool TryFormatInternal(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format) {
        ReadOnlySpan<char> fmt = format.IsEmpty ? "G".AsSpan() : format;

        if(!IsValidFormat(fmt)) {
            charsWritten = 0;
            return false;
        }

        int requiredLength = GetRequiredLength(fmt);
        if(destination.Length < requiredLength) {
            charsWritten = 0;
            return false;
        }

        charsWritten = 0;
        char specifier = fmt[0];

        if(specifier is 'G' or 'f' or 's' or 'm' or 'M') {
            this.Major.TryFormat(destination[charsWritten..], out int written);
            charsWritten += written;
        }
        if(specifier is 'G' or 'f' or 's' or 'm') {
            destination[charsWritten++] = '.';
            this.Minor.TryFormat(destination[charsWritten..], out int written);
            charsWritten += written;
        }
        if(specifier is 'G' or 'f' or 's') {
            destination[charsWritten++] = '.';
            this.Patch.TryFormat(destination[charsWritten..], out int written);
            charsWritten += written;
        }
        if(specifier is 'G' or 'f') {
            if(this.IsPreRelease) {
                destination[charsWritten++] = '-';
                this.PreRelease.AsSpan().CopyTo(destination[charsWritten..]);
                charsWritten += this.PreRelease.Length;
            }
        }
        if(specifier is 'G') {
            if(!string.IsNullOrEmpty(this.BuildMetadata)) {
                destination[charsWritten++] = '+';
                this.BuildMetadata.AsSpan().CopyTo(destination[charsWritten..]);
                charsWritten += this.BuildMetadata.Length;
            }
        }

        return true;
    }

    private int GetRequiredLength(ReadOnlySpan<char> format) {
        char specifier = format.IsEmpty ? 'G' : format[0];

        int length = 0;
        if(specifier is 'G' or 'f' or 's' or 'm' or 'M') {
            length += GetDigitCount(this.Major);
        }

        if(specifier is 'G' or 'f' or 's' or 'm') {
            length += 1 + GetDigitCount(this.Minor);
        }

        if(specifier is 'G' or 'f' or 's') {
            length += 1 + GetDigitCount(this.Patch);
        }

        if(specifier is 'G' or 'f') {
            if(this.IsPreRelease) {
                length += 1 + this.PreRelease.Length;
            }
        }
        if(specifier is 'G') {
            if(!string.IsNullOrEmpty(this.BuildMetadata)) {
                length += 1 + this.BuildMetadata.Length;
            }
        }

        return length;

        static int GetDigitCount(int n) {
            if(n < 0) {
                return n.ToString().Length;
            }

            return n switch {
                < 10 => 1,
                < 100 => 2,
                < 1000 => 3,
                < 10000 => 4,
                < 100000 => 5,
                < 1000000 => 6,
                < 10000000 => 7,
                < 100000000 => 8,
                < 1000000000 => 9,
                _ => 10
            };
        }
    }

    // A zero-allocation enumerator for splitting a span.
    private ref struct SpanSplitEnumerator {
        private ReadOnlySpan<char> _span;
        private readonly char _separator;

        public SpanSplitEnumerator(ReadOnlySpan<char> span, char separator) {
            this._span = span;
            this._separator = separator;
            this.Current = default;
        }

        public ReadOnlySpan<char> Current { get; private set; }

        public bool MoveNext() {
            if(this._span.IsEmpty) {
                return false;
            }

            int separatorIndex = this._span.IndexOf(this._separator);
            if(separatorIndex == -1) {
                this.Current = this._span;
                this._span = [];
            }
            else {
                this.Current = this._span[..separatorIndex];
                this._span = this._span[(separatorIndex + 1)..];
            }
            return true;
        }

        public readonly SpanSplitEnumerator GetEnumerator() {
            return this;
        }
    }
}