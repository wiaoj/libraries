using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace Wiaoj.Http.AspNetCore;

public static class ResponseHeaderExtensions {
    public static HttpHeaderReadResult<EntityTag> ReadEntityTag(this IHeaderDictionary headers) => ReadEntityTag(headers, HttpInputLimits.Unlimited, HttpParseMode.Strict);
    public static HttpHeaderReadResult<EntityTag> ReadEntityTag(this IHeaderDictionary headers, HttpInputLimits limits, HttpParseMode mode) => ResponseHeaderReader.ReadEntityTag(Lines(headers, HeaderNames.ETag), limits, mode);
    public static HttpHeaderReadResult<CacheControlReadResult> ReadCacheControl(this IHeaderDictionary headers) => ReadCacheControl(headers, HttpInputLimits.Unlimited);
    public static HttpHeaderReadResult<CacheControlReadResult> ReadCacheControl(this IHeaderDictionary headers, HttpInputLimits limits) => ResponseHeaderReader.ReadCacheControl(Lines(headers, HeaderNames.CacheControl), limits);
    public static HttpHeaderReadResult<VaryList> ReadVary(this IHeaderDictionary headers) => ReadVary(headers, HttpInputLimits.Unlimited);
    public static HttpHeaderReadResult<VaryList> ReadVary(this IHeaderDictionary headers, HttpInputLimits limits) => ResponseHeaderReader.ReadVary(Lines(headers, HeaderNames.Vary), limits);
    public static HttpHeaderReadResult<LinkReadResult> ReadLinks(this IHeaderDictionary headers) => ReadLinks(headers, HttpInputLimits.Unlimited, HttpParseMode.Strict);
    public static HttpHeaderReadResult<LinkReadResult> ReadLinks(this IHeaderDictionary headers, HttpInputLimits limits, HttpParseMode mode) => ResponseHeaderReader.ReadLinks(Lines(headers, HeaderNames.Link), limits, mode);
    private static IEnumerable<string?>? Lines(IHeaderDictionary headers, string name) {
        ArgumentNullException.ThrowIfNull(headers);
        return headers.TryGetValue(name, out var values) ? Enumerate(values) : null;
    }
    private static IEnumerable<string?> Enumerate(StringValues values) {
        if(values.Count == 0) yield return string.Empty;
        else for(int i = 0; i < values.Count; i++) yield return values[i];
    }
}
