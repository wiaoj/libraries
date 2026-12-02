using System.Net.Http.Headers;
using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>Replace supported client request headers using validated values. No service registration is required.</summary>
public static class HttpRequestHeadersExtensions {
    public static void SetAcceptLanguage(this HttpRequestHeaders headers, AcceptLanguageValue value) {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(value);
        Replace(headers, RequestHeaderNames.AcceptLanguage, value.ToString());
    }
    /// <summary>Replaces all four precondition fields; absent fields remove existing values.</summary>
    public static void SetPreconditions(this HttpRequestHeaders headers, RequestPreconditionSet value) {
        ArgumentNullException.ThrowIfNull(headers);
        var raw = value.ToRaw();
        Replace(headers, RequestHeaderNames.IfMatch, raw.IfMatch);
        Replace(headers, RequestHeaderNames.IfNoneMatch, raw.IfNoneMatch);
        Replace(headers, RequestHeaderNames.IfUnmodifiedSince, raw.IfUnmodifiedSince);
        Replace(headers, RequestHeaderNames.IfModifiedSince, raw.IfModifiedSince);
    }
    public static void SetIfMatch(this HttpRequestHeaders headers, EntityTagCondition value) {
        ArgumentNullException.ThrowIfNull(headers); ArgumentNullException.ThrowIfNull(value);
        Replace(headers, RequestHeaderNames.IfMatch, value.ToString());
    }
    public static void SetIfNoneMatch(this HttpRequestHeaders headers, EntityTagCondition value) {
        ArgumentNullException.ThrowIfNull(headers); ArgumentNullException.ThrowIfNull(value);
        Replace(headers, RequestHeaderNames.IfNoneMatch, value.ToString());
    }
    private static void Replace(HttpRequestHeaders headers, string name, string? value) {
        headers.Remove(name);
        if(value is not null) headers.TryAddWithoutValidation(name, value);
    }
}
