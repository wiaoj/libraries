using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

public readonly struct HttpHeaderReadResult<T> where T : notnull {
    private readonly T? _value;
    private readonly HttpValueParseStatus _status;
    internal HttpHeaderReadResult(HttpValueParseStatus status, T value) { IsPresent = true; _status = status; _value = value; }
    public bool IsPresent { get; }
    public HttpValueParseStatus Status => IsPresent ? _status : HttpValueParseStatus.Absent;
    public bool HasValue => IsPresent && Status == HttpValueParseStatus.Success;
    public T Value => HasValue ? _value! : throw new InvalidOperationException("The header is absent or was not read successfully.");
    public bool TryGetValue([MaybeNullWhen(false)] out T value) { value = HasValue ? _value! : default!; return HasValue; }
}

/// <summary>Raw-line response readers. Null source means absence; non-null empty source means a present-empty field.</summary>
public static class ResponseHeaderReader {
    public static HttpHeaderReadResult<EntityTag> ReadEntityTag(IEnumerable<string?>? lines, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(limits); if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if(lines is null) return default;
        long length = 0, count = 0; string? candidate = null;
        foreach(string? line in lines) { length += line?.Length ?? 0; count++; candidate = line; if(!limits.Allows(length, count)) return new(HttpValueParseStatus.LimitExceeded, default); }
        if(count != 1) return new(HttpValueParseStatus.Invalid, default);
        if(!EntityTag.TryParse(candidate, out var tag, mode)) return new(HasTagGrammar(candidate, mode) ? HttpValueParseStatus.Unsupported : HttpValueParseStatus.Invalid, default);
        return new(HttpValueParseStatus.Success, tag);
    }
    private static bool HasTagGrammar(string? text, HttpParseMode mode) {
        var value = text.AsSpan().Trim(HttpSyntax.OptionalWhitespace);
        if(value.StartsWith("W/", mode == HttpParseMode.Strict ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) value = value[2..];
        if(value.Length < 2 || value[0] != '"' || value[^1] != '"') return false;
        foreach(char c in value[1..^1]) if(c is < '\x21' or '"' or '\x7f' or > '\xff') return false;
        return true;
    }
    public static HttpHeaderReadResult<CacheControlReadResult> ReadCacheControl(IEnumerable<string?>? lines, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(limits); if(lines is null) return default;
        var status = CacheControlHeaderReader.TryParseLines(lines, out var value, limits); return new(status, value);
    }
    public static HttpHeaderReadResult<LinkReadResult> ReadLinks(IEnumerable<string?>? lines, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(limits); if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode)); if(lines is null) return default;
        var status = LinkHeaderReader.TryParseLines(lines, out var value, limits, mode); return new(status, value);
    }
    public static HttpHeaderReadResult<VaryList> ReadVary(IEnumerable<string?>? lines, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(limits); if(lines is null) return default;
        long length = 0, count = 0; bool invalid = false;
        InlineBuffer<string> storage = default; var fields = new ValueList<string>(storage);
        try {
            foreach(string? line in lines) {
                length += line?.Length ?? 0;
                if(!limits.Allows(length, count)) return new(HttpValueParseStatus.LimitExceeded, VaryList.Empty);
                foreach(var range in line.AsSpan().Split(',')) {
                    if(!limits.Allows(length, ++count)) return new(HttpValueParseStatus.LimitExceeded, VaryList.Empty);
                    var field = line.AsSpan()[range].Trim(HttpSyntax.OptionalWhitespace); if(field.IsEmpty) continue;
                    if(!VaryList.IsValidFieldName(field)) invalid = true; else fields.Add(field.ToString());
                }
            }
            return invalid ? new(HttpValueParseStatus.Invalid, VaryList.Empty) : new(HttpValueParseStatus.Success, VaryList.Of(fields.AsSpan()));
        } finally { fields.Dispose(); }
    }
}

public static class HttpResponseHeadersExtensions {
    public static HttpHeaderReadResult<EntityTag> ReadEntityTag(this HttpResponseHeaders headers) => ReadEntityTag(headers, HttpInputLimits.Unlimited, HttpParseMode.Strict);
    public static HttpHeaderReadResult<EntityTag> ReadEntityTag(this HttpResponseHeaders headers, HttpInputLimits limits, HttpParseMode mode) => ResponseHeaderReader.ReadEntityTag(Lines(headers, "ETag"), limits, mode);
    public static HttpHeaderReadResult<CacheControlReadResult> ReadCacheControl(this HttpResponseHeaders headers) => ReadCacheControl(headers, HttpInputLimits.Unlimited);
    public static HttpHeaderReadResult<CacheControlReadResult> ReadCacheControl(this HttpResponseHeaders headers, HttpInputLimits limits) => ResponseHeaderReader.ReadCacheControl(Lines(headers, "Cache-Control"), limits);
    public static HttpHeaderReadResult<VaryList> ReadVary(this HttpResponseHeaders headers) => ReadVary(headers, HttpInputLimits.Unlimited);
    public static HttpHeaderReadResult<VaryList> ReadVary(this HttpResponseHeaders headers, HttpInputLimits limits) => ResponseHeaderReader.ReadVary(Lines(headers, "Vary"), limits);
    public static HttpHeaderReadResult<LinkReadResult> ReadLinks(this HttpResponseHeaders headers) => ReadLinks(headers, HttpInputLimits.Unlimited, HttpParseMode.Strict);
    public static HttpHeaderReadResult<LinkReadResult> ReadLinks(this HttpResponseHeaders headers, HttpInputLimits limits, HttpParseMode mode) => ResponseHeaderReader.ReadLinks(Lines(headers, "Link"), limits, mode);
    private static IEnumerable<string?>? Lines(HttpResponseHeaders headers, string name) {
        ArgumentNullException.ThrowIfNull(headers);
        return headers.NonValidated.TryGetValues(name, out var values) ? values : null;
    }
}
