using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>Raw-line response readers. Null source means absence; non-null empty source means a present-empty field.</summary>
internal static class ResponseHeaderReader {
    public static HttpResult<EntityTag> ReadEntityTag(IEnumerable<string?>? lines, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(limits); if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if(lines is null) return new HttpAbsent();
        long length = 0, count = 0; string? candidate = null;
        foreach(string? line in lines) { length += line?.Length ?? 0; count++; candidate = line; if(!limits.Allows(length, count)) return new(HttpParseStatus.LimitExceeded, default); }
        if(count != 1) return new(HttpParseStatus.Invalid, default);
        if(!EntityTag.TryParse(candidate, out var tag, mode)) return new(HasTagGrammar(candidate, mode) ? HttpParseStatus.Unsupported : HttpParseStatus.Invalid, default);
        return new(HttpParseStatus.Success, tag);
    }
    private static bool HasTagGrammar(string? text, HttpParseMode mode) {
        var value = text.AsSpan().Trim(HttpSyntax.OptionalWhitespace);
        if(value.StartsWith("W/", mode == HttpParseMode.Strict ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) value = value[2..];
        if(value.Length < 2 || value[0] != '"' || value[^1] != '"') return false;
        foreach(char c in value[1..^1]) if(c is < '\x21' or '"' or '\x7f' or > '\xff') return false;
        return true;
    }
    public static HttpResult<CacheControl> ReadCacheControl(IEnumerable<string?>? lines, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(limits); if(lines is null) return new HttpAbsent();
        return CacheControl.ReadLines(lines, limits);
    }
    public static HttpResult<LinkHeader> ReadLinks(IEnumerable<string?>? lines, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(limits); if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode)); if(lines is null) return new HttpAbsent();
        return LinkHeader.ReadLines(lines, limits, mode);
    }
    public static HttpResult<VaryList> ReadVary(IEnumerable<string?>? lines, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(limits); if(lines is null) return new HttpAbsent();
        long length = 0, count = 0; bool invalid = false;
        InlineBuffer<string> storage = default; var fields = new ValueList<string>(storage);
        try {
            foreach(string? line in lines) {
                length += line?.Length ?? 0;
                if(!limits.Allows(length, count)) return new(HttpParseStatus.LimitExceeded, VaryList.Empty);
                foreach(var range in line.AsSpan().Split(',')) {
                    if(!limits.Allows(length, ++count)) return new(HttpParseStatus.LimitExceeded, VaryList.Empty);
                    var field = line.AsSpan()[range].Trim(HttpSyntax.OptionalWhitespace); if(field.IsEmpty) continue;
                    if(!VaryList.IsValidFieldName(field)) invalid = true; else fields.Add(field.ToString());
                }
            }
            return invalid ? new(HttpParseStatus.Invalid, VaryList.Empty) : new(HttpParseStatus.Success, VaryList.Of(fields.AsSpan()));
        } finally { fields.Dispose(); }
    }
}
