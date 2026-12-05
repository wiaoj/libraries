using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Wiaoj.Primitives.JsonConverters;

namespace Wiaoj.Primitives;
/// <summary>
/// Represents a Unix Timestamp in MILLISECONDS (milliseconds elapsed since 1970-01-01 00:00:00 UTC).
/// This value object wraps a <see cref="long"/> to ensure type safety, eliminates "primitive obsession",
/// and provides high-performance parsing/formatting capabilities without overhead.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Design Philosophy:</strong> This struct hides complex formatting interfaces (like <see cref="IFormatProvider"/>) 
/// from the public API to keep usage simple, as Unix Timestamps are fundamentally raw integers invariant of culture.
/// However, it strictly implements modern .NET interfaces (<see cref="ISpanParsable{TSelf}"/>, <see cref="ISpanFormattable"/>, etc.) 
/// explicitly to ensure compatibility with generic math, JSON serializers, and Minimal APIs.
/// </para>
/// <para>
/// Stores precision up to milliseconds.
/// </para>
/// </remarks>
[DebuggerDisplay("{ToString(),nq}")]
[JsonConverter(typeof(UnixTimestampJsonConverter))]
public readonly record struct UnixTimestamp :
    IComparable<UnixTimestamp>,
    IComparable,
    ISpanParsable<UnixTimestamp>,
    IFormattable,
    ISpanFormattable,
    IUtf8SpanParsable<UnixTimestamp>,
    IUtf8SpanFormattable,
    IAdditionOperators<UnixTimestamp, TimeSpan, UnixTimestamp>,
    ISubtractionOperators<UnixTimestamp, TimeSpan, UnixTimestamp>,
    ISubtractionOperators<UnixTimestamp, UnixTimestamp, TimeSpan>,
    IComparisonOperators<UnixTimestamp, UnixTimestamp, bool> {

    // -------------------------------------------------------------------------
    // CONSTANTS & FIELDS
    // -------------------------------------------------------------------------

    private readonly long _milliseconds;
    private const long MinUnixMillis = -62135596800000; // 0001-01-01
    private const long MaxUnixMillis = 253402300799999; // 9999-12-31
    private const long MillisecondsPerDay = 86400000;

    /// <summary>
    /// Represents the minimum representable Unix timestamp in seconds (-62,135,596,800), corresponding to 0001-01-01T00:00:00Z.
    /// Matches <see cref="DateTimeOffset.MinValue"/>.
    /// </summary>
    public const long MinSeconds = MinUnixMillis / 1000; // -62135596800

    /// <summary>
    /// Represents the maximum representable Unix timestamp in seconds (253,402,300,799), corresponding to 9999-12-31T23:59:59Z.
    /// Matches <see cref="DateTimeOffset.MaxValue"/>.
    /// </summary>
    public const long MaxSeconds = MaxUnixMillis / 1000; //  253402300799

    /// <summary>
    /// Represents the Unix Epoch (1970-01-01T00:00:00Z). Value is 0.
    /// </summary>
    public static UnixTimestamp Epoch { get; } = new(0);

    /// <summary>
    /// Represents the minimum representable timestamp (0001-01-01T00:00:00.000Z).
    /// Matches <see cref="DateTimeOffset.MinValue"/>.
    /// </summary>
    public static UnixTimestamp MinValue { get; } = new(MinUnixMillis);

    /// <summary>
    /// Represents the maximum representable timestamp (9999-12-31T23:59:59.999Z).
    /// Matches <see cref="DateTimeOffset.MaxValue"/>.
    /// </summary>
    public static UnixTimestamp MaxValue { get; } = new(MaxUnixMillis);

    /// <summary>
    /// Gets the number of seconds since the Unix Epoch.
    /// </summary>
    public long TotalSeconds => this._milliseconds / 1000;

    /// <summary>
    /// Gets the raw number of milliseconds since the Unix Epoch.
    /// </summary>
    /// <value>The milliseconds as a <see cref="long"/>.</value>
    public long TotalMilliseconds => this._milliseconds;

    /// <summary>
    /// Writes the signed count of Unix milliseconds as eight big-endian bytes.
    /// </summary>
    /// <param name="destination">The destination span. Only its first eight bytes are written.</param>
    /// <returns><see langword="true"/> if written; otherwise <see langword="false"/> and the span is unchanged.</returns>
    public bool TryWriteBytes(Span<byte> destination) =>
        BinaryPrimitives.TryWriteInt64BigEndian(destination, this._milliseconds);

    /// <summary>
    /// Gets the absolute number of ticks that represent the date and time of this instance 
    /// based on the .NET <see cref="DateTime"/> standard (starting from January 1, 0001).
    /// </summary>
    /// <remarks>
    /// This property is fully compatible with the <see cref="DateTime(long)"/> constructor. 
    /// It effectively bridges the gap between the Unix Epoch (1970) and the .NET Zero-point (0001).
    /// </remarks>
    /// <value>The number of ticks from the year 0001 to the current timestamp.</value>
    public long Ticks => ToDateTimeOffset().Ticks;

    /// <summary>
    /// Gets the total number of ticks (100-nanosecond intervals) elapsed since the 
    /// Unix Epoch (January 1, 1970 00:00:00 UTC).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <strong>Warning:</strong> This value is NOT compatible with the <see cref="DateTime(long)"/> constructor, 
    /// as .NET expects ticks to start from the year 0001. Using this value directly in a <see cref="DateTime"/> 
    /// will result in a date relative to the year 0001 (e.g., the year 0057 for current dates).
    /// </para>
    /// <para>
    /// This property has millisecond precision, meaning the last four digits will always be zero.
    /// </para>
    /// </remarks>
    /// <value>The number of ticks since the 1970-01-01 epoch.</value>
    public long UnixTicks => this._milliseconds * TimeSpan.TicksPerMillisecond;

    private UnixTimestamp(long milliseconds) {
        this._milliseconds = milliseconds;
    }

    // -------------------------------------------------------------------------
    // FACTORIES
    // -------------------------------------------------------------------------

    /// <summary>
    /// Gets the current Unix timestamp based on <see cref="DateTimeOffset.UtcNow"/>.
    /// </summary>
    /// <value>A <see cref="UnixTimestamp"/> representing the current moment.</value>
    public static UnixTimestamp Now => From(DateTimeOffset.UtcNow);

    /// <summary>
    /// Creates a <see cref="UnixTimestamp"/> from raw seconds.
    /// </summary>
    /// <param name="seconds">The seconds elapsed since Epoch.</param>
    /// <returns>A new <see cref="UnixTimestamp"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="seconds"/> is outside the valid range (-62,135,596,800 to 253,402,300,799).</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnixTimestamp FromSeconds(long seconds) {
        Preca.ThrowIfOutOfRange(seconds, MinSeconds, MaxSeconds);

        return new UnixTimestamp(seconds * 1000);
    }

    /// <summary>
    /// Creates a <see cref="UnixTimestamp"/> from raw milliseconds.
    /// </summary>
    /// <param name="milliseconds">The milliseconds elapsed since Epoch.</param>
    /// <returns>A new <see cref="UnixTimestamp"/> instance.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="milliseconds"/> is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnixTimestamp FromMilliseconds(long milliseconds) {
        Preca.ThrowIfOutOfRange(milliseconds, MinUnixMillis, MaxUnixMillis);

        return new UnixTimestamp(milliseconds);
    }

    /// <summary>
    /// Tries to create a <see cref="UnixTimestamp"/> from raw seconds, without throwing for untrusted input such as a JWT
    /// <c>exp</c> claim.
    /// </summary>
    /// <param name="seconds">The seconds elapsed since Epoch.</param>
    /// <param name="result">The timestamp, or <see langword="default"/> when <paramref name="seconds"/> is out of range.</param>
    /// <returns><see langword="true"/> if <paramref name="seconds"/> is within <see cref="MinSeconds"/>…<see cref="MaxSeconds"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryFromSeconds(long seconds, out UnixTimestamp result) {
        if(seconds is >= MinSeconds and <= MaxSeconds) {
            result = new UnixTimestamp(seconds * 1000);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Tries to create a <see cref="UnixTimestamp"/> from raw milliseconds, without throwing for untrusted input.
    /// </summary>
    /// <param name="milliseconds">The milliseconds elapsed since Epoch.</param>
    /// <param name="result">The timestamp, or <see langword="default"/> when <paramref name="milliseconds"/> is out of range.</param>
    /// <returns><see langword="true"/> if <paramref name="milliseconds"/> is within <see cref="MinValue"/>…<see cref="MaxValue"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryFromMilliseconds(long milliseconds, out UnixTimestamp result) {
        if(milliseconds is >= MinUnixMillis and <= MaxUnixMillis) {
            result = new UnixTimestamp(milliseconds);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Creates a <see cref="UnixTimestamp"/> from a <see cref="DateTimeOffset"/>.
    /// </summary>
    /// <param name="dateTimeOffset">The date time offset to convert.</param>
    /// <returns>A new <see cref="UnixTimestamp"/> corresponding to the UTC instant of the input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnixTimestamp From(DateTimeOffset dateTimeOffset) {
        return new UnixTimestamp(dateTimeOffset.ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Creates a <see cref="UnixTimestamp"/> from a <see cref="DateTime"/>. 
    /// </summary>
    /// <param name="dateTime">The date time to convert.</param>
    /// <returns>A new <see cref="UnixTimestamp"/>.</returns>
    /// <remarks>
    /// If the <see cref="DateTime.Kind"/> is <see cref="DateTimeKind.Local"/>, it is converted to UTC. 
    /// If <see cref="DateTimeKind.Unspecified"/>, it is assumed to be UTC.
    /// </remarks>
    public static UnixTimestamp From(DateTime dateTime) {
        if(dateTime.Kind == DateTimeKind.Local) {
            dateTime = dateTime.ToUniversalTime();
        }
        else if(dateTime.Kind == DateTimeKind.Unspecified) {
            dateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
        }

        return new UnixTimestamp(((DateTimeOffset)dateTime).ToUnixTimeMilliseconds());
    }

    /// <summary>
    /// Creates a <see cref="UnixTimestamp"/> from a <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">The time provider to get the current UTC instant from.</param>
    /// <returns>A new <see cref="UnixTimestamp"/> representing the current time in UTC.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="timeProvider"/> is null.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static UnixTimestamp From(TimeProvider timeProvider) {
        Preca.ThrowIfNull(timeProvider);

        return new UnixTimestamp(timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
    }

    // -------------------------------------------------------------------------
    // FLUENT ARITHMETIC
    // -------------------------------------------------------------------------

    /// <summary>
    /// Adds the specified <see cref="TimeSpan"/> to this instance.
    /// </summary>
    /// <param name="timeSpan">The time interval to add. Can be negative.</param>
    /// <returns>A new <see cref="UnixTimestamp"/> representing the future or past instant.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp Add(TimeSpan timeSpan) {
        return this + timeSpan;
    }

    /// <summary>
    /// Adds the specified number of milliseconds to this instance.
    /// </summary>
    /// <param name="milliseconds">The number of milliseconds to add. Can be negative.</param>
    /// <returns>A new <see cref="UnixTimestamp"/> representing the future or past instant.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the result is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp AddMilliseconds(long milliseconds) {
        return Offset(this._milliseconds, milliseconds, nameof(milliseconds));
    }

    /// <summary>
    /// Adds the specified number of seconds to this instance.
    /// </summary>
    /// <param name="seconds">The number of seconds to add. Can be fractional and negative.</param>
    /// <returns>A new <see cref="UnixTimestamp"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp AddSeconds(double seconds) {
        return this + TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Adds the specified number of minutes to this instance.
    /// </summary>
    /// <param name="minutes">The number of minutes to add. Can be fractional and negative.</param>
    /// <returns>A new <see cref="UnixTimestamp"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp AddMinutes(double minutes) {
        return this + TimeSpan.FromMinutes(minutes);
    }

    /// <summary>
    /// Adds the specified number of hours to this instance.
    /// </summary>
    /// <param name="hours">The number of hours to add. Can be fractional and negative.</param>
    /// <returns>A new <see cref="UnixTimestamp"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp AddHours(double hours) {
        return this + TimeSpan.FromHours(hours);
    }

    /// <summary>
    /// Adds the specified number of days to this instance.
    /// </summary>
    /// <param name="days">The number of days to add. Can be fractional and negative.</param>
    /// <returns>A new <see cref="UnixTimestamp"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp AddDays(double days) {
        return this + TimeSpan.FromDays(days);
    }

    // -------------------------------------------------------------------------
    // PRECISION MANAGEMENT & ROUNDING
    // -------------------------------------------------------------------------

    /// <summary>
    /// Truncates the timestamp to the nearest second, setting the millisecond component to zero.
    /// </summary>
    /// <returns>A new <see cref="UnixTimestamp"/> with seconds precision.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp TruncateToSeconds() {
        return new UnixTimestamp((this._milliseconds / 1000) * 1000);
    }

    /// <summary>
    /// Truncates the timestamp to the nearest minute, setting both seconds and milliseconds to zero.
    /// </summary>
    /// <returns>A new <see cref="UnixTimestamp"/> with minutes precision.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp TruncateToMinutes() {
        return new UnixTimestamp((this._milliseconds / 60000) * 60000);
    }

    /// <summary>
    /// Truncates the timestamp to the start of the current day (00:00:00) in Universal Coordinated Time (UTC).
    /// </summary>
    /// <remarks>
    /// Uses high-performance integer math instead of allocating DateTime objects.
    /// This is highly useful for grouping database records by day or normalizing time-series data.
    /// </remarks> 
    /// <returns>A new <see cref="UnixTimestamp"/> representing midnight of the same UTC day.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnixTimestamp TruncateToDay() {
        long ms = this._milliseconds;
        long mod = ms % MillisecondsPerDay;
        if(ms < 0 && mod != 0) {
            mod += MillisecondsPerDay;
        }
        return new UnixTimestamp(ms - mod);
    }

    // -------------------------------------------------------------------------
    // DOMAIN LOGIC & COMPARISON HELPERS
    // -------------------------------------------------------------------------

    /// <summary>
    /// Checks if this timestamp falls within a specific range.
    /// </summary>
    /// <param name="start">The inclusive start timestamp.</param>
    /// <param name="end">The inclusive end timestamp.</param>
    /// <returns><see langword="true"/> if the current timestamp is between the start and end (inclusive); otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBetween(UnixTimestamp start, UnixTimestamp end) {
        return this._milliseconds >= start._milliseconds && this._milliseconds <= end._milliseconds;
    }

    /// <summary>
    /// Checks if this timestamp is strictly before another timestamp.
    /// </summary>
    /// <param name="other">The timestamp to compare against.</param>
    /// <returns><see langword="true"/> if this instance is older/before the other; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsBefore(UnixTimestamp other) {
        return this._milliseconds < other._milliseconds;
    }

    /// <summary>
    /// Checks if this timestamp is strictly after another timestamp.
    /// </summary>
    /// <param name="other">The timestamp to compare against.</param>
    /// <returns><see langword="true"/> if this instance is newer/after the other; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsAfter(UnixTimestamp other) {
        return this._milliseconds > other._milliseconds;
    }

    /// <summary>
    /// Calculates the time elapsed since the specified past timestamp.
    /// </summary>
    /// <param name="other">The past timestamp.</param>
    /// <returns>A <see cref="TimeSpan"/> representing the duration between the two timestamps.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan ElapsedSince(UnixTimestamp other) {
        return this - other;
    }

    // -------------------------------------------------------------------------
    // CONVERSIONS (Instance Methods)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Converts the timestamp to a UTC <see cref="DateTimeOffset"/>.
    /// </summary>
    /// <returns>A UTC DateTimeOffset.</returns>
    public DateTimeOffset ToDateTimeOffset() {
        return DateTimeOffset.FromUnixTimeMilliseconds(this._milliseconds);
    }

    /// <summary>
    /// Converts the timestamp to a UTC <see cref="DateTime"/>.
    /// </summary>
    /// <returns>A UTC DateTime.</returns>
    public DateTime ToDateTimeUtc() {
        return ToDateTimeOffset().UtcDateTime;
    }

    /// <summary>
    /// Converts the timestamp to a Local <see cref="DateTime"/>.
    /// </summary>
    /// <returns>A Local DateTime.</returns>
    public DateTime ToDateTimeLocal() {
        return ToDateTimeOffset().LocalDateTime;
    }

    // -------------------------------------------------------------------------
    // OPERATORS & CASTING
    // -------------------------------------------------------------------------

    /// <inheritdoc cref="IAdditionOperators{TSelf, TOther, TResult}.op_Addition(TSelf, TOther)" />
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the result is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    public static UnixTimestamp operator +(UnixTimestamp left, TimeSpan right) {
        return Offset(left._milliseconds, (long)right.TotalMilliseconds, nameof(right));
    }

    /// <inheritdoc cref="ISubtractionOperators{TSelf, TOther, TResult}.op_Subtraction(TSelf, TOther)" />
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the result is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    public static UnixTimestamp operator -(UnixTimestamp left, TimeSpan right) {
        return Offset(left._milliseconds, -(Int128)(long)right.TotalMilliseconds, nameof(right));
    }

    /// <summary>
    /// Adds <paramref name="delta"/> to <paramref name="milliseconds"/> without wrapping around, like
    /// <see cref="DateTimeOffset.Add(TimeSpan)"/>.
    /// </summary>
    private static UnixTimestamp Offset(long milliseconds, Int128 delta, string paramName) {
        Int128 result = milliseconds + delta;
        if(result < MinUnixMillis || result > MaxUnixMillis) {
            throw new ArgumentOutOfRangeException(
                paramName,
                $"The result is outside the range of {nameof(UnixTimestamp)} ({MinUnixMillis} to {MaxUnixMillis} milliseconds).");
        }

        return new UnixTimestamp((long)result);
    }

    /// <inheritdoc cref="ISubtractionOperators{TSelf, TOther, TResult}.op_Subtraction(TSelf, TOther)" />
    public static TimeSpan operator -(UnixTimestamp left, UnixTimestamp right) {
        return TimeSpan.FromMilliseconds(left._milliseconds - right._milliseconds);
    }

    // Comparators

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThan(TSelf, TOther)" />
    public static bool operator >(UnixTimestamp left, UnixTimestamp right) {
        return left._milliseconds > right._milliseconds;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThan(TSelf, TOther)" />
    public static bool operator <(UnixTimestamp left, UnixTimestamp right) {
        return left._milliseconds < right._milliseconds;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_GreaterThanOrEqual(TSelf, TOther)" />
    public static bool operator >=(UnixTimestamp left, UnixTimestamp right) {
        return left._milliseconds >= right._milliseconds;
    }

    /// <inheritdoc cref="IComparisonOperators{TSelf, TOther, TResult}.op_LessThanOrEqual(TSelf, TOther)" />
    public static bool operator <=(UnixTimestamp left, UnixTimestamp right) {
        return left._milliseconds <= right._milliseconds;
    }

    /// <inheritdoc/>
    public int CompareTo(UnixTimestamp other) {
        return this._milliseconds.CompareTo(other._milliseconds);
    }

    /// <inheritdoc/>
    int IComparable.CompareTo(object? obj) {
        if(obj is null) return 1;
        if(obj is UnixTimestamp other) return CompareTo(other);
        throw new ArgumentException($"Object must be of type {nameof(UnixTimestamp)}.", nameof(obj));
    }

    // Casting - Primitive
    /// <summary>Implicitly converts to <see cref="long"/> (milliseconds) to allow easy math operations if needed.</summary>
    public static explicit operator long(UnixTimestamp ts) {
        return ts._milliseconds;
    }

    /// <summary>Explicitly converts <see cref="long"/> (milliseconds) to <see cref="UnixTimestamp"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="milliseconds"/> is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    public static explicit operator UnixTimestamp(long milliseconds) {
        return FromMilliseconds(milliseconds);
    }

    // Casting - DateTimeOffset
    /// <summary>Implicitly converts a <see cref="UnixTimestamp"/> to a <see cref="DateTimeOffset"/>.</summary>
    public static implicit operator DateTimeOffset(UnixTimestamp ts) {
        return ts.ToDateTimeOffset();
    }

    /// <summary>Implicitly converts a <see cref="DateTimeOffset"/> to a <see cref="UnixTimestamp"/>.</summary>
    public static implicit operator UnixTimestamp(DateTimeOffset dto) {
        return From(dto);
    }

    #region Formatting (ISpanFormattable, IUtf8SpanFormattable, IFormattable)

    /// <summary>
    /// Returns a string representation of the timestamp in ISO 8601 UTC format.
    /// </summary>
    /// <returns>A string like "2024-02-11T22:43:00.000Z".</returns>
    public override string ToString() {
        return ToStringInternal(null, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Returns a string representation of the timestamp using the specified format.
    /// </summary>
    /// <param name="format">
    /// The format to use. 
    /// <list type="bullet">
    ///   <item><term>null or empty</term><description>ISO 8601 UTC format (e.g., "2024-02-11T22:43:00.000Z")</description></item>
    ///   <item><term>"R" or "N"</term><description>Raw milliseconds as a string (e.g., "1707689241000")</description></item>
    ///   <item><term>Custom</term><description>Any valid DateTime format (e.g., "yyyy-MM-dd")</description></item>
    /// </list>
    /// </param>
    /// <returns>A formatted string representation of the timestamp.</returns>
    public string ToString(string? format) {
        return ToString(format, null);
    }

    /// <summary>
    /// Formats the value of the current instance using the specified format and format provider.
    /// </summary>
    /// <param name="format">The format string.</param>
    /// <param name="formatProvider">The format provider.</param>
    /// <returns>A formatted string representation of the timestamp.</returns>
    public string ToString(string? format, IFormatProvider? formatProvider) {
        return ToStringInternal(format, formatProvider ?? CultureInfo.InvariantCulture);
    }

    private string ToStringInternal(string? format, IFormatProvider? formatProvider) {
        bool isRawRequest = format is "R" or "r" or "N" or "n";
        bool isOutOfRange = this._milliseconds is < MinUnixMillis or > MaxUnixMillis;

        if(isRawRequest || isOutOfRange) {
            return this._milliseconds.ToString(formatProvider);
        }

        if(string.IsNullOrEmpty(format)) {
            return ToDateTimeOffset().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", formatProvider);
        }

        return ToDateTimeOffset().ToString(format, formatProvider);
    }

    /// <summary>
    /// Tries to format the timestamp into the destination character span.
    /// </summary>
    /// <param name="destination">The destination character span.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        return TryFormat(destination, out charsWritten, default, null);
    }

    /// <summary>
    /// Tries to format the timestamp into the destination character span using the specified format.
    /// </summary>
    /// <param name="destination">The destination character span.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <param name="format">The format span.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format) {
        return TryFormat(destination, out charsWritten, format, null);
    }

    /// <summary>
    /// Tries to format the timestamp into the destination character span using the specified format and provider.
    /// </summary>
    /// <param name="destination">The destination character span.</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <param name="format">The format span.</param>
    /// <param name="provider">The format provider.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        bool isRawRequest = format.Equals("R", StringComparison.OrdinalIgnoreCase) || format.Equals("N", StringComparison.OrdinalIgnoreCase);
        bool isOutOfRange = this._milliseconds is < MinUnixMillis or > MaxUnixMillis;

        if(isRawRequest || isOutOfRange) {
            return this._milliseconds.TryFormat(destination, out charsWritten, format, provider);
        }

        if(format.IsEmpty) {
            return ToDateTimeOffset().TryFormat(destination, out charsWritten, "yyyy-MM-ddTHH:mm:ss.fffZ", provider);
        }

        return ToDateTimeOffset().TryFormat(destination, out charsWritten, format, provider);
    }

    /// <summary>
    /// Tries to format the timestamp into the destination UTF-8 byte span.
    /// </summary>
    /// <param name="utf8Destination">The destination byte span.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten) {
        return TryFormat(utf8Destination, out bytesWritten, default, null);
    }

    /// <summary>
    /// Tries to format the timestamp into the destination UTF-8 byte span using the specified format.
    /// </summary>
    /// <param name="utf8Destination">The destination byte span.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written.</param>
    /// <param name="format">The format span.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format) {
        return TryFormat(utf8Destination, out bytesWritten, format, null);
    }

    /// <summary>
    /// Tries to format the timestamp into the destination UTF-8 byte span using the specified format and provider.
    /// </summary>
    /// <param name="utf8Destination">The destination byte span.</param>
    /// <param name="bytesWritten">When this method returns, contains the number of bytes written.</param>
    /// <param name="format">The format span.</param>
    /// <param name="provider">The format provider.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider) {
        bool isRawRequest = format.Equals("R", StringComparison.OrdinalIgnoreCase) || format.Equals("N", StringComparison.OrdinalIgnoreCase);
        bool isOutOfRange = this._milliseconds is < MinUnixMillis or > MaxUnixMillis;

        if(isRawRequest || isOutOfRange) {
            return this._milliseconds.TryFormat(utf8Destination, out bytesWritten, format, provider);
        }

        if(format.IsEmpty) {
            return ToDateTimeUtc().TryFormat(utf8Destination, out bytesWritten, "yyyy-MM-ddTHH:mm:ss.fffZ", provider);
        }

        return ToDateTimeUtc().TryFormat(utf8Destination, out bytesWritten, format, provider);
    }

    #endregion

    #region Parsing

    /// <summary>
    /// Parses a string containing raw milliseconds into a <see cref="UnixTimestamp"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <returns>The parsed timestamp.</returns>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="s"/> is null.</exception>
    /// <exception cref="FormatException">Thrown if the string is not a valid integer, or is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    public static UnixTimestamp Parse(string s) {
        Preca.ThrowIfNull(s);
        return Parse(s.AsSpan());
    }

    /// <summary>
    /// Parses a character span containing raw milliseconds into a <see cref="UnixTimestamp"/>.
    /// </summary>
    /// <param name="s">The span to parse.</param>
    /// <returns>The parsed timestamp.</returns>
    /// <exception cref="FormatException">Thrown if the span is not a valid integer, or is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    public static UnixTimestamp Parse(ReadOnlySpan<char> s) {
        if(TryParse(s, out UnixTimestamp result)) {
            return result;
        }
        throw new FormatException($"Invalid Unix Timestamp format: '{s}'");
    }

    /// <summary>
    /// Parses a UTF-8 byte span containing raw milliseconds into a <see cref="UnixTimestamp"/>.
    /// </summary>
    /// <param name="utf8Text">The UTF-8 byte span to parse.</param>
    /// <returns>The parsed timestamp.</returns>
    /// <exception cref="FormatException">Thrown if the input is not a valid UTF-8 integer sequence, or is outside <see cref="MinValue"/>…<see cref="MaxValue"/>.</exception>
    public static UnixTimestamp Parse(ReadOnlySpan<byte> utf8Text) {
        if(TryParse(utf8Text, out UnixTimestamp result)) {
            return result;
        }
        throw new FormatException("Invalid UTF-8 sequence for Unix Timestamp.");
    }

    /// <summary>
    /// Tries to parse a string containing raw milliseconds into a <see cref="UnixTimestamp"/>.
    /// </summary>
    /// <param name="s">The string to parse.</param>
    /// <param name="result">When this method returns, contains the parsed timestamp if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse([NotNullWhen(true)] string? s, out UnixTimestamp result) {
        if(s is null) {
            result = default;
            return false;
        }
        return TryParse(s.AsSpan(), out result);
    }

    /// <summary>
    /// Tries to parse a character span containing raw milliseconds into a <see cref="UnixTimestamp"/>.
    /// </summary>
    /// <param name="s">The span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed timestamp if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<char> s, out UnixTimestamp result) {
        if(long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long milliseconds)) {
            return TryFromMilliseconds(milliseconds, out result);
        }
        result = default;
        return false;
    }

    /// <summary>
    /// Tries to parse a UTF-8 byte span into a <see cref="UnixTimestamp"/>.
    /// </summary>
    /// <param name="utf8Text">The UTF-8 byte span to parse.</param>
    /// <param name="result">When this method returns, contains the parsed timestamp if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParse(ReadOnlySpan<byte> utf8Text, out UnixTimestamp result) {
        if(Utf8Parser.TryParse(utf8Text, out long milliseconds, out int bytesConsumed) && bytesConsumed == utf8Text.Length) {
            return TryFromMilliseconds(milliseconds, out result);
        }
        result = default;
        return false;
    }

    #endregion

    #region Explicit Interface Implementations (IParsable, ISpanParsable, IUtf8SpanParsable)

    static UnixTimestamp IParsable<UnixTimestamp>.Parse(string s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool IParsable<UnixTimestamp>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out UnixTimestamp result) {
        return TryParse(s, out result);
    }

    static UnixTimestamp ISpanParsable<UnixTimestamp>.Parse(ReadOnlySpan<char> s, IFormatProvider? provider) {
        return Parse(s);
    }

    static bool ISpanParsable<UnixTimestamp>.TryParse(ReadOnlySpan<char> s, IFormatProvider? provider, out UnixTimestamp result) {
        return TryParse(s, out result);
    }

    static UnixTimestamp IUtf8SpanParsable<UnixTimestamp>.Parse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider) {
        return Parse(utf8Text);
    }

    static bool IUtf8SpanParsable<UnixTimestamp>.TryParse(ReadOnlySpan<byte> utf8Text, IFormatProvider? provider, out UnixTimestamp result) {
        return TryParse(utf8Text, out result);
    }

    #endregion

    #region Alternate Comparers (.NET 10 Alternate Lookup)

    /// <summary>
    /// Gets an equality comparer that performs equality comparisons on <see cref="UnixTimestamp"/>
    /// and supports zero-allocation alternate lookups using <see cref="ReadOnlySpan{Char}"/>.
    /// </summary>
    public static IEqualityComparer<UnixTimestamp> OrdinalComparer => UnixTimestampOrdinalComparer.Instance;

    private sealed class UnixTimestampOrdinalComparer : IEqualityComparer<UnixTimestamp>, IAlternateEqualityComparer<ReadOnlySpan<char>, UnixTimestamp> {
        public static UnixTimestampOrdinalComparer Instance { get; } = new();

        public bool Equals(UnixTimestamp x, UnixTimestamp y) {
            return x._milliseconds == y._milliseconds;
        }

        public int GetHashCode(UnixTimestamp obj) {
            return obj._milliseconds.GetHashCode();
        }

        public bool Equals(ReadOnlySpan<char> alternate, UnixTimestamp other) {
            if(long.TryParse(alternate, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)) {
                return ms == other._milliseconds;
            }
            return false;
        }

        public int GetHashCode(ReadOnlySpan<char> alternate) {
            if(long.TryParse(alternate, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)) {
                return ms.GetHashCode();
            }
            return 0;
        }

        public UnixTimestamp Create(ReadOnlySpan<char> alternate) {
            return UnixTimestamp.Parse(alternate);
        }
    }

    #endregion
}