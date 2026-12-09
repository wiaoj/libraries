using Wiaoj.Http.Internal;
using System.Globalization;

namespace Wiaoj.Http;

/// <summary>Who may hold the response.</summary>
public enum CacheVisibility
{
    /// <summary>No visibility directive.</summary>
    Unspecified = 0,

    /// <summary><c>public</c> — shared caches may store it (RFC 9111 §5.2.2.9).</summary>
    Public = 1,

    /// <summary><c>private</c> — only the requester's cache may store it (RFC 9111 §5.2.2.7).</summary>
    Private = 2,
}

/// <summary>
/// A <c>Cache-Control</c> response directive list (RFC 9111, plus RFC 5861 <c>stale-*</c> and
/// RFC 8246 <c>immutable</c>) that writes itself in a fixed order.
/// </summary>
/// <remarks>
/// <see cref="Immutable"/> exists because the grammar needs it; a revision-versioned API must not use
/// it, since <c>immutable</c> tells a cache "never revalidate this URI" while the URI's content does change.
/// </remarks>
public readonly record struct CacheControl {
    private readonly CacheControlReadResult? _source;
    private readonly int _overrides;
    private CacheControl(CacheControlReadResult source) { _source = source; }
    public IReadOnlyList<CacheDirective> Directives {
        get {
            if(_source is not null && _overrides == 0) return _source;
            CacheControlParser.TryParse(ToString(), out var directives);
            return directives;
        }
    }
    private bool ReadsSource(int bit) => _source is not null && (_overrides & bit) == 0;
    private bool HasDirective(string name) => _source is not null && _source.Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    private int? SourceSeconds(string name) {
        if(_source is null) return null;
        foreach(var directive in _source) if(directive.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            return int.TryParse(directive.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) ? seconds : null;
        return null;
    }
    public CacheControl WithDirective(CacheDirective directive) {
        if(directive.IsEmpty) throw new ArgumentException("A default directive is invalid.", nameof(directive));
        var values = Directives.Where(d => !d.Name.Equals(directive.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        values.Add(directive);
        return Parse(new CacheControlReadResult(values.ToArray()).ToString());
    }
    public CacheControl WithoutDirective(string name) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new CacheControl(new CacheControlReadResult(Directives.Where(d => !d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray()));
    }
    public static CacheControl Parse(string text, HttpInputLimits? limits = null) => Read(text, limits).GetValueOrThrow();
    public static bool TryParse(string text, out CacheControl value, HttpInputLimits? limits = null) => Read(text, limits).TryGetValue(out value);
    public static HttpReadResult<CacheControl> Read(string? text, HttpInputLimits? limits = null) =>
        ReadLines(text is null ? null : new[] { text }, limits);
    internal static HttpReadResult<CacheControl> ReadLines(IEnumerable<string?>? lines, HttpInputLimits? limits = null) {
        if(lines is null) return default;
        var status = CacheControlParser.TryParseLines(lines, out var value, limits ?? HttpInputLimits.Unlimited);
        return status == HttpReadStatus.Success ? HttpReadResult<CacheControl>.Success(new CacheControl(value)) : HttpReadResult<CacheControl>.Failure(status);
    }
    /// <summary>Reads a directive duration without confusing an unrepresentable value with absence.</summary>
    public HttpReadResult<TimeSpan> ReadDuration(string directiveName) {
        ArgumentException.ThrowIfNullOrWhiteSpace(directiveName);
        foreach(var directive in Directives) if(directive.Name.Equals(directiveName, StringComparison.OrdinalIgnoreCase)) {
            if(!long.TryParse(directive.Value, NumberStyles.None, CultureInfo.InvariantCulture, out long seconds) || seconds > TimeSpan.MaxValue.Ticks / TimeSpan.TicksPerSecond)
                return HttpReadResult<TimeSpan>.Failure(HttpReadStatus.Unsupported);
            return HttpReadResult<TimeSpan>.Success(TimeSpan.FromTicks(seconds * TimeSpan.TicksPerSecond));
        }
        return default;
    }
    internal HttpReadStatus TryGetPolicy(out CacheControl policy) {
        if(_source is null) { policy = this; return HttpReadStatus.Success; }
        return CacheControlParser.TryParse(ToString(), out var source) == HttpReadStatus.Success
            ? source.TryGetPolicy(out policy) : FailPolicy(out policy);
    }
    private static HttpReadStatus FailPolicy(out CacheControl policy) { policy = default; return HttpReadStatus.Invalid; }

    private const int FormattingCapacity = 256; // Bounded directive set, including four Int32 durations.
    private readonly CacheVisibility _visibility;
    public CacheVisibility Visibility {
        get => ReadsSource(1) ? HasDirective("public") ? CacheVisibility.Public : HasDirective("private") ? CacheVisibility.Private : CacheVisibility.Unspecified : _visibility;
        init { _visibility = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(Visibility)); _overrides |= 1; }
    }
    private readonly int? _MaxAge;
    public int? MaxAge {
        get => ReadsSource(2) ? SourceSeconds("max-age") : _MaxAge;
        init { _MaxAge = Check(value, nameof(MaxAge)); _overrides |= 2; }
    }
    private readonly int? _SharedMaxAge;
    public int? SharedMaxAge {
        get => ReadsSource(4) ? SourceSeconds("s-maxage") : _SharedMaxAge;
        init { _SharedMaxAge = Check(value, nameof(SharedMaxAge)); _overrides |= 4; }
    }
    private readonly int? _StaleWhileRevalidate;
    public int? StaleWhileRevalidate {
        get => ReadsSource(8) ? SourceSeconds("stale-while-revalidate") : _StaleWhileRevalidate;
        init { _StaleWhileRevalidate = Check(value, nameof(StaleWhileRevalidate)); _overrides |= 8; }
    }
    private readonly int? _StaleIfError;
    public int? StaleIfError {
        get => ReadsSource(16) ? SourceSeconds("stale-if-error") : _StaleIfError;
        init { _StaleIfError = Check(value, nameof(StaleIfError)); _overrides |= 16; }
    }
    private readonly bool _MustRevalidate;
    public bool MustRevalidate {
        get => ReadsSource(32) ? HasDirective("must-revalidate") : _MustRevalidate;
        init { _MustRevalidate = value; _overrides |= 32; }
    }
    private readonly bool _NoCache;
    public bool NoCache {
        get => ReadsSource(64) ? HasDirective("no-cache") : _NoCache;
        init { _NoCache = value; _overrides |= 64; }
    }
    private readonly bool _NoStore;
    public bool NoStore {
        get => ReadsSource(128) ? HasDirective("no-store") : _NoStore;
        init { _NoStore = value; _overrides |= 128; }
    }
    private readonly bool _Immutable;
    public bool Immutable {
        get => ReadsSource(256) ? HasDirective("immutable") : _Immutable;
        init { _Immutable = value; _overrides |= 256; }
    }
    internal CacheControl(CacheVisibility Visibility, int? MaxAge, int? SharedMaxAge, int? StaleWhileRevalidate, int? StaleIfError, bool MustRevalidate, bool NoCache, bool NoStore, bool Immutable) {
        this.Visibility = Visibility;
        this.MaxAge = MaxAge;
        this.SharedMaxAge = SharedMaxAge;
        this.StaleWhileRevalidate = StaleWhileRevalidate;
        this.StaleIfError = StaleIfError;
        this.MustRevalidate = MustRevalidate;
        this.NoCache = NoCache;
        this.NoStore = NoStore;
        this.Immutable = Immutable;
    }
    internal void Deconstruct(out CacheVisibility Visibility, out int? MaxAge, out int? SharedMaxAge, out int? StaleWhileRevalidate, out int? StaleIfError, out bool MustRevalidate, out bool NoCache, out bool NoStore, out bool Immutable) {
        Visibility = this.Visibility;
        MaxAge = this.MaxAge;
        SharedMaxAge = this.SharedMaxAge;
        StaleWhileRevalidate = this.StaleWhileRevalidate;
        StaleIfError = this.StaleIfError;
        MustRevalidate = this.MustRevalidate;
        NoCache = this.NoCache;
        NoStore = this.NoStore;
        Immutable = this.Immutable;
    }
    /// <summary>Shared-cache friendly: <c>public, max-age=…</c> with optional RFC 5861 extensions.</summary>
    /// <exception cref="ArgumentOutOfRangeException">A duration is negative.</exception>
    public static CacheControl Public(int maxAgeSeconds) => new() { Visibility=CacheVisibility.Public, MaxAge=Checked(maxAgeSeconds,nameof(maxAgeSeconds)) };
    public static CacheControl Public(int maxAgeSeconds, int staleWhileRevalidateSeconds) => Public(maxAgeSeconds) with { StaleWhileRevalidate=Checked(staleWhileRevalidateSeconds,nameof(staleWhileRevalidateSeconds)) };
    public static CacheControl Public(int maxAgeSeconds, int staleWhileRevalidateSeconds, int staleIfErrorSeconds) => Public(maxAgeSeconds,staleWhileRevalidateSeconds) with { StaleIfError=Checked(staleIfErrorSeconds,nameof(staleIfErrorSeconds)) };
    public static CacheControl NeverStore => new() { NoStore=true };
    public static CacheControl Private() => new() { Visibility=CacheVisibility.Private };
    public static CacheControl Private(int maxAgeSeconds) => Private() with { MaxAge=Checked(maxAgeSeconds,nameof(maxAgeSeconds)) };

    /// <summary>
    /// Renders the directives. Order is fixed so that an unchanged configuration produces a byte-identical
    /// header; otherwise a diff of two responses would show a cache-control change where nothing changed.
    /// </summary>
    public bool Equals(CacheControl other) => StringComparer.Ordinal.Equals(ToString(), other.ToString());
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
    public static CacheControl Public(TimeSpan maxAge) => Public(DurationSeconds(maxAge));
    public static CacheControl Private(TimeSpan maxAge) => new() { Visibility = CacheVisibility.Private, MaxAge = DurationSeconds(maxAge) };
    private static int DurationSeconds(TimeSpan duration) {
        if(duration < TimeSpan.Zero || duration.Ticks % TimeSpan.TicksPerSecond != 0 || duration.TotalSeconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(duration), "Use a nonnegative whole-second duration within Int32 range.");
        return (int)(duration.Ticks / TimeSpan.TicksPerSecond);
    }
    private string FormatSource() {
        if(_overrides == 0) return _source!.ToString();
        var retained = new List<CacheDirective>();
        foreach(var directive in _source!) {
            int bit = directive.Name switch { "public" or "private" => 1, "max-age" => 2, "s-maxage" => 4,
                "stale-while-revalidate" => 8, "stale-if-error" => 16, "must-revalidate" => 32,
                "no-cache" => 64, "no-store" => 128, "immutable" => 256, _ => 0 };
            if((_overrides & bit) == 0) retained.Add(directive);
        }
        var changes = new CacheControl(_visibility, _MaxAge, _SharedMaxAge, _StaleWhileRevalidate, _StaleIfError, _MustRevalidate, _NoCache, _NoStore, _Immutable);
        CacheControlParser.TryParse(changes.ToString(), out var added);
        retained.AddRange(added);
        return new CacheControlReadResult(retained.ToArray()).ToString();
    }
    public override string ToString() {
        if(_source is not null) return FormatSource();
        if(NoStore) return CacheDirectives.NoStore;
        Span<char> output = stackalloc char[FormattingCapacity];
        return new string(output[..Write(output)]);
    }
    public int GetFormattedLength() {
        if(_source is not null) return FormatSource().Length;
        Span<char> output = stackalloc char[FormattingCapacity];
        return Write(output);
    }
    /// <summary>Insufficient capacity leaves the entire destination unchanged and reports zero written.</summary>
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        charsWritten = 0;
        if(_source is not null) return HeaderFormatting.TryCopy(FormatSource(), destination, out charsWritten);
        Span<char> output = stackalloc char[FormattingCapacity];
        int length = Write(output);
        if(!output[..length].TryCopyTo(destination)) return false;
        charsWritten = length; return true;
    }
    private int Write(Span<char> output) {
        if(NoStore) { CacheDirectives.NoStore.AsSpan().CopyTo(output); return CacheDirectives.NoStore.Length; }
        int written = 0;
        Add(output, ref written, Visibility switch { CacheVisibility.Public => CacheDirectives.Public, CacheVisibility.Private => CacheDirectives.Private, _ => null });
        Add(output, ref written, NoCache ? CacheDirectives.NoCache : null);
        Pair(output, ref written, CacheDirectives.MaxAge, MaxAge);
        Pair(output, ref written, CacheDirectives.SharedMaxAge, SharedMaxAge);
        Pair(output, ref written, CacheDirectives.StaleWhileRevalidate, StaleWhileRevalidate);
        Pair(output, ref written, CacheDirectives.StaleIfError, StaleIfError);
        Add(output, ref written, MustRevalidate ? CacheDirectives.MustRevalidate : null);
        Add(output, ref written, Immutable ? CacheDirectives.Immutable : null);
        return written;
    }
    private static void Add(Span<char> output, ref int written, string? text) {
        if(text is null) return;
        if(written > 0) { output[written++] = HttpSyntax.ListSeparator; output[written++] = HttpSyntax.Space; }
        text.AsSpan().CopyTo(output[written..]); written += text.Length;
    }
    private static void Pair(Span<char> output, ref int written, string name, int? value) {
        if(value is null) return;
        Add(output, ref written, name);
        output[written++] = HttpSyntax.Assignment;
        value.Value.TryFormat(output[written..], out int count, provider: CultureInfo.InvariantCulture);
        written += count;
    }

    private static int? Check(int? seconds, string parameterName)
    {
        if(seconds is null) {
            return null;
        }

        _ = Checked(seconds.Value, parameterName);
        return seconds;
    }

    private static int Checked(int seconds, string parameterName)
    {
        if(seconds < 0) {
            throw new ArgumentOutOfRangeException(parameterName, seconds, "Cache durations are delta-seconds and cannot be negative.");
        }

        return seconds;
    }
}
