using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Wiaoj.Http.AspNetCore;

public static class ResponseHeaderExtensions {
    public static HttpReadResult<EntityTag> ReadEntityTag(this IHeaderDictionary headers, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadEntityTag(Lines(headers, HeaderNames.ETag), limits ?? HttpInputLimits.Unlimited, mode);
    public static HttpReadResult<CacheControl> ReadCacheControl(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadCacheControl(Lines(headers, HeaderNames.CacheControl), limits ?? HttpInputLimits.Unlimited);
    public static HttpReadResult<VaryList> ReadVary(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadVary(Lines(headers, HeaderNames.Vary), limits ?? HttpInputLimits.Unlimited);
    public static HttpReadResult<LinkHeader> ReadLinks(this IHeaderDictionary headers, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadLinks(Lines(headers, HeaderNames.Link), limits ?? HttpInputLimits.Unlimited, mode);
    private static IEnumerable<string?>? Lines(IHeaderDictionary headers, string name) {
        ArgumentNullException.ThrowIfNull(headers);
        return headers.TryGetValue(name, out var values) ? Enumerate(values) : null;
    }
    private static IEnumerable<string?> Enumerate(StringValues values) {
        if(values.Count == 0) yield return string.Empty;
        else for(int i = 0; i < values.Count; i++) yield return values[i];
    }
}
