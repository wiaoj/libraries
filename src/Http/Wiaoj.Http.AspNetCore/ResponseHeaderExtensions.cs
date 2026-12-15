using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

public static class ResponseHeaderExtensions {
    public static HttpResult<EntityTag> ReadEntityTag(this IHeaderDictionary headers, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadEntityTag(Lines(headers, HeaderNames.ETag), limits ?? HttpInputLimits.Unlimited, mode);
    public static HttpResult<CacheControl> ReadCacheControl(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadCacheControl(Lines(headers, HeaderNames.CacheControl), limits ?? HttpInputLimits.Unlimited);
    public static HttpResult<VaryList> ReadVary(this IHeaderDictionary headers, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadVary(Lines(headers, HeaderNames.Vary), limits ?? HttpInputLimits.Unlimited);
    public static HttpResult<LinkHeader> ReadLinks(this IHeaderDictionary headers, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadLinks(Lines(headers, HeaderNames.Link), limits ?? HttpInputLimits.Unlimited, mode);
    private static IEnumerable<string?>? Lines(IHeaderDictionary headers, string name) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        return headers.TryGetValue(name, out var values) ? Enumerate(values) : null;
    }
    private static IEnumerable<string?> Enumerate(StringValues values) {
        if(values.Count == 0) yield return string.Empty;
        else for(int i = 0; i < values.Count; i++) yield return values[i];
    }
}
