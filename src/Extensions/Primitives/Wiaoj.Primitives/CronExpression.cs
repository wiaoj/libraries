using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;
using Wiaoj.Primitives.JsonConverters;

namespace Wiaoj.Primitives;
/// <summary>
/// Represents a validated Cron expression with five fields, or six/seven fields including seconds and an optional year.
/// </summary>
/// <remarks>
/// Validates field counts, numeric bounds, month/weekday aliases, lists, ranges and positive integer steps.
/// Five-field expressions omit seconds; years are limited to 1970-2099 and numeric weekdays to 0-7.
/// Aliases are case-insensitive and restricted to their month or weekday field. Range endpoints are validated
/// independently, allowing wrapping ranges. Day fields also support ?, L, LW, L-n, nW, dL and d#n
/// (where d is a weekday number or alias and n in d#n is 1-5). Special day tokens must occupy the entire field.
/// Scheduler-specific extensions such as C, H and macros are not supported. Calendar feasibility,
/// weekday numbering conventions, wrapping-range interpretation and relationships between day fields
/// remain the scheduler's responsibility. Empty input is invalid; <see cref="Empty"/> is an uninitialized sentinel.
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[JsonConverter(typeof(CronExpressionJsonConverter))]
[TypeConverter(typeof(CronExpressionTypeConverter))]
public readonly record struct CronExpression :
    IEquatable<CronExpression>,
    IComparable<CronExpression>,
    IComparable,
    IParsable<CronExpression>,
    ISpanParsable<CronExpression>,
    IUtf8SpanParsable<CronExpression>,
    ISpanFormattable,
    IUtf8SpanFormattable,
    IFormattable,
    IComparisonOperators<CronExpression, CronExpression, bool> {
    // Allowed characters in a valid Cron expression (Digits, letters for months/days, and symbols * ? / , - L W #)
    private static readonly SearchValues<char> ValidCronChars = SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz *?/,-#LWC");
    private static readonly SearchValues<byte> ValidCronBytes = SearchValues.Create("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz *?/,-#LWC"u8);

    private readonly string _value;

    /// <summary>
    /// Gets the underlying Cron expression string.
    /// </summary>
    public string Value => this._value ?? string.Empty;

    /// <summary>Gets whether this value is the empty (uninitialized) sentinel.</summary>
    public bool IsEmpty => string.IsNullOrEmpty(this._value);

    /// <summary>
    /// Represents an empty (uninitialized) Cron expression.
    /// </summary>
    public static CronExpression Empty { get; } = new(string.Empty);

    private CronExpression(string value) {
        this._value = value;
    }

    #region Common Defaults (Factory Constants)

    /// <summary>Runs every minute ("* * * * *").</summary>
    public static CronExpression Minutely { get; } = new("* * * * *");

    /// <summary>Runs at the top of every hour ("0 * * * *").</summary>
    public static CronExpression Hourly { get; } = new("0 * * * *");

    /// <summary>Runs at midnight every day ("0 0 * * *").</summary>
    public static CronExpression Daily { get; } = new("0 0 * * *");

    /// <summary>Runs at midnight on Sunday every week ("0 0 * * 0").</summary>
    public static CronExpression Weekly { get; } = new("0 0 * * 0");

    /// <summary>Runs at midnight on the first day of every month ("0 0 1 * *").</summary>
    public static CronExpression Monthly { get; } = new("0 0 1 * *");

    /// <summary>Runs at midnight on January 1st every year ("0 0 1 1 *").</summary>
    public static CronExpression Yearly { get; } = new("0 0 1 1 *");

    #endregion

    #region Parsing (Public API)

    /// <summary>
    /// Parses a string into a <see cref="CronExpression"/>.
    /// </summary>
    public static CronExpression Parse(string s) {
        Preca.ThrowIfNull(s);
        return Parse(s.AsSpan());
    }

    /// <summary>
    /// Parses a character span into a <see cref="CronExpression"/>.
    /// </summary>
    public static CronExpression Parse(ReadOnlySpan<char> s) {
        if(TryParseInternal(s, out CronExpression result)) return result;
        throw new FormatException("Invalid Cron expression format.");
    }

    /// <summary>
    /// Parses a UTF-8 byte span into a <see cref="CronExpression"/>.
    /// </summary>
    public static CronExpression Parse(ReadOnlySpan<byte> utf8Text) {
        if(TryParseInternal(utf8Text, out CronExpression result)) return result;
        throw new FormatException("Invalid Cron expression UTF-8 format.");
    }

    /// <summary>
    /// Tries to parse a string into a <see cref="CronExpression"/>.
    /// </summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out CronExpression result) {
        if(s is null) { result = default; return false; }
        return TryParseInternal(s.AsSpan(), out result);
    }

    /// <summary>
    /// Tries to parse a character span into a <see cref="CronExpression"/>.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, out CronExpression result) {
        return TryParseInternal(s, out result);
    }

    /// <summary>
    /// Tries to parse a UTF-8 byte span into a <see cref="CronExpression"/>.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out CronExpression result) {
        return TryParseInternal(utf8Text, out result);
    }

    #endregion

    #region Explicit Interface Implementations (IParsable, ISpanParsable, IUtf8SpanParsable)

    static CronExpression IParsable<CronExpression>.Parse(string s, IFormatProvider? provider) => Parse(s);
    static bool IParsable<CronExpression>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out CronExpression result) => TryParse(s, out result);
    static CronExpression ISpanParsable<CronExpression>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) => Parse(s);
    static bool ISpanParsable<CronExpression>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out CronExpression result) => TryParse(s, out result);
    static CronExpression IUtf8SpanParsable<CronExpression>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) => Parse(utf8Text);
    static bool IUtf8SpanParsable<CronExpression>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out CronExpression result) => TryParse(utf8Text, out result);

    #endregion

    #region Internal Validation Logic (Zero-Allocation)

    [SkipLocalsInit]
    private static bool TryParseInternal(ReadOnlySpan<char> s, out CronExpression result) {
        ReadOnlySpan<char> trimmed = s.Trim();
        if(trimmed.IsEmpty) {
            result = default;
            return false;
        }

        // 1. SIMD Karakter Kontrolü
        if(trimmed.IndexOfAnyExcept(ValidCronChars) >= 0) {
            result = default;
            return false;
        }

        // 2. İlk Geçiş: Toplam Alan Sayısını Say (Validasyon için kritik)
        int totalFields = 1;
        bool inSpace = false;
        for(int i = 0; i < trimmed.Length; i++) {
            if(char.IsWhiteSpace(trimmed[i])) {
                if(!inSpace) {
                    totalFields++;
                    inSpace = true;
                }
            }
            else inSpace = false;
        }

        if(totalFields is < 5 or > 7) {
            result = default;
            return false;
        }

        // 3. İkinci Geçiş: Segmentleri Ayır ve Mantıksal Validasyon Yap
        int currentFieldIndex = 0;
        int pos = 0;
        while(pos < trimmed.Length) {
            while(pos < trimmed.Length && char.IsWhiteSpace(trimmed[pos])) pos++;
            if(pos >= trimmed.Length) break;

            int start = pos;
            while(pos < trimmed.Length && !char.IsWhiteSpace(trimmed[pos])) pos++;

            ReadOnlySpan<char> segment = trimmed[start..pos];
            currentFieldIndex++;

            if(!IsValidSegment(segment, currentFieldIndex, totalFields)) {
                result = default;
                return false;
            }
        }

        result = new CronExpression(trimmed.IndexOf("  ") >= 0
            ? NormalizeSpaces(trimmed)
            : trimmed.ToString());
        return true;
    }

    [SkipLocalsInit]
    private static bool TryParseInternal(ReadOnlySpan<byte> utf8Text, out CronExpression result) {
        // Trim standard ASCII whitespace bytes
        while(utf8Text.Length > 0 && IsAsciiWhiteSpace(utf8Text[0])) utf8Text = utf8Text[1..];
        while(utf8Text.Length > 0 && IsAsciiWhiteSpace(utf8Text[^1])) utf8Text = utf8Text[..^1];

        if(utf8Text.IsEmpty) {
            result = default;
            return false;
        }

        // SIMD validation
        if(utf8Text.IndexOfAnyExcept(ValidCronBytes) >= 0) {
            result = default;
            return false;
        }

        // Convert safe UTF8 to Char Span for structural validation
        int charCount = Encoding.UTF8.GetCharCount(utf8Text);
        Span<char> charBuffer = charCount <= 256 ? stackalloc char[charCount] : new char[charCount];
        int written = Encoding.UTF8.GetChars(utf8Text, charBuffer);

        return TryParseInternal(charBuffer[..written], out result);
    }

    private static bool IsAsciiWhiteSpace(byte value) => value is 32 or >= 9 and <= 13;

    private static bool IsValidSegment(ReadOnlySpan<char> segment, int fieldIndex, int totalFields) {
        int logicalIndex = totalFields == 5 ? fieldIndex + 1 : fieldIndex;
        if(IsValidDayToken(segment, fieldIndex, totalFields, logicalIndex)) return true;

        // Validate every list item; empty items (including a trailing comma) are invalid.
        while(true) {
            int comma = segment.IndexOf(',');
            ReadOnlySpan<char> item = comma < 0 ? segment : segment[..comma];
            if(!IsValidRangeOrStep(item, fieldIndex, totalFields)) return false;
            if(comma < 0) return true;
            segment = segment[(comma + 1)..];
        }
    }

    private static bool IsValidRangeOrStep(ReadOnlySpan<char> item, int fieldIndex, int totalFields) {
        int slash = item.IndexOf('/');
        if(slash >= 0) {
            // None rejects signs, additional slashes, whitespace and integer overflow.
            if(!TryParseNumber(item[(slash + 1)..], out int step) || step <= 0) return false;
            item = item[..slash];
        }

        if(item.SequenceEqual("*")) return true;
        int dash = item.IndexOf('-');
        if(dash < 0) return IsValidValue(item, fieldIndex, totalFields);
        return IsValidValue(item[..dash], fieldIndex, totalFields)
            && IsValidValue(item[(dash + 1)..], fieldIndex, totalFields);
    }

    private static bool IsValidDayToken(ReadOnlySpan<char> token, int fieldIndex, int totalFields, int logicalIndex) {
        if(logicalIndex is not (4 or 6)) return false;
        if(token.SequenceEqual("?")) return true;

        if(logicalIndex == 4) {
            if(token.Equals("L", StringComparison.OrdinalIgnoreCase)
                || token.Equals("LW", StringComparison.OrdinalIgnoreCase)) return true;
            if(token.StartsWith("L-", StringComparison.OrdinalIgnoreCase)) {
                return TryParseNumber(token[2..], out int offset) && offset is >= 0 and <= 30;
            }
            return token.Length > 1 && (token[^1] is 'W' or 'w')
                && TryParseNumber(token[..^1], out int day) && day is >= 1 and <= 31;
        }

        if(token.Equals("L", StringComparison.OrdinalIgnoreCase)) return true;
        if(token.Length > 1 && (token[^1] is 'L' or 'l')) {
            return IsValidValue(token[..^1], fieldIndex, totalFields);
        }
        int hash = token.IndexOf('#');
        return hash > 0 && IsValidValue(token[..hash], fieldIndex, totalFields)
            && TryParseNumber(token[(hash + 1)..], out int occurrence) && occurrence is >= 1 and <= 5;
    }

    private static bool TryParseNumber(ReadOnlySpan<char> token, out int value)
        => int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool IsValidValue(ReadOnlySpan<char> token, int fieldIndex, int totalFields) {
        if(TryParseNumber(token, out int value)) return IsValidFieldValue(fieldIndex, totalFields, value);
        int logicalIndex = totalFields == 5 ? fieldIndex + 1 : fieldIndex;
        return IsValidAlias(token, logicalIndex);
    }

    private static string NormalizeSpaces(ReadOnlySpan<char> s) {
        Span<char> buffer = stackalloc char[s.Length];
        int index = 0;
        bool inSpace = false;

        for(int i = 0; i < s.Length; i++) {
            char c = s[i];
            if(char.IsWhiteSpace(c)) {
                if(!inSpace) {
                    buffer[index++] = ' ';
                    inSpace = true;
                }
            }
            else {
                buffer[index++] = c;
                inSpace = false;
            }
        }

        return buffer[..index].ToString();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidFieldValue(int fieldIndex, int totalFields, int value) {

        int logicalIndex = (totalFields == 5) ? fieldIndex + 1 : fieldIndex;

        return logicalIndex switch {
            1 => value is >= 0 and <= 59,    // Saniye
            2 => value is >= 0 and <= 59,    // Dakika
            3 => value is >= 0 and <= 23,    // Saat
            4 => value is >= 1 and <= 31,    // Gün
            5 => value is >= 1 and <= 12,    // Ay
            6 => value is >= 0 and <= 7,     // Hafta Günü
            7 => value is >= 1970 and <= 2099, // Yıl
            _ => false
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidAlias(ReadOnlySpan<char> segment, int logicalIndex) {
        if(segment.Length != 3) return false;
        if(logicalIndex is not (5 or 6)) return false;

        // SWAR (SIMD Within A Register) Tekniği
        // & 0xDF maskesi ASCII harflerini bitwise seviyesinde anında büyük harfe (A-Z) çevirir.
        // Bu sayede StringComparison.OrdinalIgnoreCase maliyetinden kurtuluruz.
        uint c0 = (uint)(segment[0] & 0xDF);
        uint c1 = (uint)(segment[1] & 0xDF);
        uint c2 = (uint)(segment[2] & 0xDF);

        // 3 karakteri birleştirerek tek bir 24-bit (uint) sayı haline getiriyoruz
        uint packed = (c0 << 16) | (c1 << 8) | c2;

        // Artık 3 harfli string kontrolü değil, inanılmaz hızlı bir tam sayı (integer) lookup yapıyoruz.
        return logicalIndex == 6 ? packed switch {
            // --- GÜNLER ---
            0x53554E => true, // SUN (S=0x53, U=0x55, N=0x4E)
            0x4D4F4E => true, // MON
            0x545545 => true, // TUE
            0x574544 => true, // WED
            0x544855 => true, // THU
            0x465249 => true, // FRI
            0x534154 => true, // SAT

            _ => false
        } : packed switch {
            // --- AYLAR ---
            0x4A414E => true, // JAN
            0x464542 => true, // FEB
            0x4D4152 => true, // MAR
            0x415052 => true, // APR
            0x4D4159 => true, // MAY
            0x4A554E => true, // JUN
            0x4A554C => true, // JUL
            0x415547 => true, // AUG
            0x534550 => true, // SEP
            0x4F4354 => true, // OCT
            0x4E4F56 => true, // NOV
            0x444543 => true, // DEC

            // Geçersiz bir kelimeyse (örneğin "abc" -> 0x414243)
            _ => false
        };
    }

    #endregion

    #region Formatting & Operators

    /// <inheritdoc/>
    public override string ToString() => this.Value;

    /// <summary>
    /// Returns the string representation of the Cron expression.
    /// </summary>
    public string ToString(string? format) => this.Value;

    /// <summary>
    /// Returns the string representation of the Cron expression with the specified format provider.
    /// </summary>
    public string ToString(string? format, IFormatProvider? formatProvider) => this.Value;

    /// <summary>
    /// Attempts to format the value of the current instance into the provided span of characters.
    /// </summary>
    public bool TryFormat(Span<char> destination, out int charsWritten) => TryFormat(destination, out charsWritten, default, null);

    /// <summary>
    /// Attempts to format the value of the current instance into the provided span of characters using the specified format.
    /// </summary>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format) => TryFormat(destination, out charsWritten, format, null);

    /// <summary>
    /// Attempts to format the value of the current instance into the provided span of characters using the specified format and provider.
    /// </summary>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        if(this.Value.AsSpan().TryCopyTo(destination)) {
            charsWritten = this.Value.Length;
            return true;
        }
        charsWritten = 0;
        return false;
    }

    /// <summary>
    /// Attempts to format the value of the current instance into the provided UTF-8 byte span.
    /// </summary>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) => TryFormat(utf8Destination, out bytesWritten, default, null);

    /// <summary>
    /// Attempts to format the value of the current instance into the provided UTF-8 byte span using the specified format.
    /// </summary>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format) => TryFormat(utf8Destination, out bytesWritten, format, null);

    /// <summary>
    /// Attempts to format the value of the current instance into the provided UTF-8 byte span using the specified format and provider.
    /// </summary>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        if(string.IsNullOrEmpty(this._value)) { bytesWritten = 0; return true; }
        if(utf8Destination.Length < this._value.Length) { bytesWritten = 0; return false; }
        bytesWritten = Encoding.UTF8.GetBytes(this._value.AsSpan(), utf8Destination);
        return true;
    }

    /// <summary>Implicit conversion to string.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator string(CronExpression cron) => cron.Value;

    /// <summary>Explicit conversion from string.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator CronExpression(string s) => Parse(s);

    /// <inheritdoc/>
    public bool Equals(CronExpression other) => string.Equals(this.Value, other.Value, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(this.Value);

    /// <inheritdoc/>
    public int CompareTo(CronExpression other) => string.Compare(this.Value, other.Value, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public int CompareTo(object? obj) {
        if(obj is null) return 1;
        if(obj is CronExpression other) return CompareTo(other);
        throw new ArgumentException($"Object must be of type {nameof(CronExpression)}.", nameof(obj));
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThan(TSelf, TOther)" />
    public static bool operator >(CronExpression left, CronExpression right) => left.CompareTo(right) > 0;

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThan(TSelf, TOther)" />
    public static bool operator <(CronExpression left, CronExpression right) => left.CompareTo(right) < 0;

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThanOrEqual(TSelf, TOther)" />
    public static bool operator >=(CronExpression left, CronExpression right) => left.CompareTo(right) >= 0;

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThanOrEqual(TSelf, TOther)" />
    public static bool operator <=(CronExpression left, CronExpression right) => left.CompareTo(right) <= 0;

    #endregion

    #region Alternate Comparers (.NET 10 Alternate Lookup)

    /// <summary>
    /// Gets an equality comparer that performs case-insensitive ordinal comparisons on <see cref="CronExpression"/>
    /// and supports zero-allocation alternate lookups using <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    public static IEqualityComparer<CronExpression> OrdinalIgnoreCaseComparer => CronExpressionOrdinalIgnoreCaseComparer.Instance;

    /// <summary>
    /// Gets an equality comparer that performs ordinal comparisons on <see cref="CronExpression"/>
    /// and supports zero-allocation alternate lookups using <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    public static IEqualityComparer<CronExpression> OrdinalComparer => CronExpressionOrdinalComparer.Instance;

    private sealed class CronExpressionOrdinalIgnoreCaseComparer : IEqualityComparer<CronExpression>, IAlternateEqualityComparer<ReadOnlySpan<char>, CronExpression> {
        public static CronExpressionOrdinalIgnoreCaseComparer Instance { get; } = new();

        public bool Equals(CronExpression x, CronExpression y) => string.Equals(x.Value, y.Value, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(CronExpression obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Value);

        public bool Equals(ReadOnlySpan<char> alternate, CronExpression other) => alternate.Equals(other.Value.AsSpan(), StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(ReadOnlySpan<char> alternate) => string.GetHashCode(alternate, StringComparison.OrdinalIgnoreCase);

        public CronExpression Create(ReadOnlySpan<char> alternate) => CronExpression.Parse(alternate);
    }

    private sealed class CronExpressionOrdinalComparer : IEqualityComparer<CronExpression>, IAlternateEqualityComparer<ReadOnlySpan<char>, CronExpression> {
        public static CronExpressionOrdinalComparer Instance { get; } = new();

        public bool Equals(CronExpression x, CronExpression y) => string.Equals(x.Value, y.Value, StringComparison.Ordinal);

        public int GetHashCode(CronExpression obj) => obj.Value.GetHashCode(StringComparison.Ordinal);

        public bool Equals(ReadOnlySpan<char> alternate, CronExpression other) => alternate.SequenceEqual(other.Value.AsSpan());

        public int GetHashCode(ReadOnlySpan<char> alternate) => string.GetHashCode(alternate, StringComparison.Ordinal);

        public CronExpression Create(ReadOnlySpan<char> alternate) => CronExpression.Parse(alternate);
    }

    #endregion
}

/// <inheritdoc/>
public sealed class CronExpressionTypeConverter : TypeConverter {
    /// <inheritdoc/>
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) {
        return sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);
    }

    /// <inheritdoc/>
    public override object? ConvertFrom(ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object value) {
        if(value is string str) {
            return CronExpression.Parse(str);
        }
        return base.ConvertFrom(context, culture, value);
    }

    /// <inheritdoc/>
    public override bool CanConvertTo(ITypeDescriptorContext? context, Type? destinationType) {
        return destinationType == typeof(string) || base.CanConvertTo(context, destinationType);
    }

    /// <inheritdoc/>
    public override object? ConvertTo(ITypeDescriptorContext? context, System.Globalization.CultureInfo? culture, object? value, Type destinationType) {
        if(destinationType == typeof(string) && value is CronExpression cron) {
            return cron.Value;
        }
        return base.ConvertTo(context, culture, value, destinationType);
    }
}
