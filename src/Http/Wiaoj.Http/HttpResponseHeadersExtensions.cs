using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

public static class HttpResponseHeadersExtensions {
    public static HttpReadResult<EntityTag> ReadEntityTag(this HttpResponseHeaders headers, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadEntityTag(Lines(headers, "ETag"), limits ?? HttpInputLimits.Unlimited, mode);
    public static HttpReadResult<CacheControl> ReadCacheControl(this HttpResponseHeaders headers, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadCacheControl(Lines(headers, "Cache-Control"), limits ?? HttpInputLimits.Unlimited);
    public static HttpReadResult<VaryList> ReadVary(this HttpResponseHeaders headers, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadVary(Lines(headers, "Vary"), limits ?? HttpInputLimits.Unlimited);
    public static HttpReadResult<LinkHeader> ReadLinks(this HttpResponseHeaders headers, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ResponseHeaderReader.ReadLinks(Lines(headers, "Link"), limits ?? HttpInputLimits.Unlimited, mode);
    private static IEnumerable<string?>? Lines(HttpResponseHeaders headers, string name) {
        ArgumentNullException.ThrowIfNull(headers);
        return headers.NonValidated.TryGetValues(name, out var values) ? values : null;
    }
}
