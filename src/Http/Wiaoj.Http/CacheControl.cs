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
    private const int FormattingCapacity = 256; // Bounded directive set, including four Int32 durations.
    private readonly CacheVisibility _visibility;
    public CacheVisibility Visibility { get => _visibility; init => _visibility = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(Visibility)); }
    private readonly int? _MaxAge;
    public int? MaxAge { get => _MaxAge; init => _MaxAge = Check(value, nameof(MaxAge)); }
    private readonly int? _SharedMaxAge;
    public int? SharedMaxAge { get => _SharedMaxAge; init => _SharedMaxAge = Check(value, nameof(SharedMaxAge)); }
    private readonly int? _StaleWhileRevalidate;
    public int? StaleWhileRevalidate { get => _StaleWhileRevalidate; init => _StaleWhileRevalidate = Check(value, nameof(StaleWhileRevalidate)); }
    private readonly int? _StaleIfError;
    public int? StaleIfError { get => _StaleIfError; init => _StaleIfError = Check(value, nameof(StaleIfError)); }
    public bool MustRevalidate { get; init; }
    public bool NoCache { get; init; }
    public bool NoStore { get; init; }
    public bool Immutable { get; init; }
    public CacheControl(CacheVisibility Visibility, int? MaxAge, int? SharedMaxAge, int? StaleWhileRevalidate, int? StaleIfError, bool MustRevalidate, bool NoCache, bool NoStore, bool Immutable) {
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
    public void Deconstruct(out CacheVisibility Visibility, out int? MaxAge, out int? SharedMaxAge, out int? StaleWhileRevalidate, out int? StaleIfError, out bool MustRevalidate, out bool NoCache, out bool NoStore, out bool Immutable) {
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
    public static CacheControl Private() => new() { Visibility=CacheVisibility.Private, MustRevalidate=true };
    public static CacheControl Private(int maxAgeSeconds) => Private() with { MaxAge=Checked(maxAgeSeconds,nameof(maxAgeSeconds)) };

    /// <summary>
    /// Renders the directives. Order is fixed so that an unchanged configuration produces a byte-identical
    /// header; otherwise a diff of two responses would show a cache-control change where nothing changed.
    /// </summary>
    public override string ToString() {
        if(NoStore) return CacheDirectives.NoStore;
        Span<char> output = stackalloc char[FormattingCapacity];
        return new string(output[..Write(output)]);
    }
    public int GetFormattedLength() {
        Span<char> output = stackalloc char[FormattingCapacity];
        return Write(output);
    }
    /// <summary>Insufficient capacity leaves the entire destination unchanged and reports zero written.</summary>
    public bool TryFormat(Span<char> destination, out int charsWritten) {
        charsWritten = 0;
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
