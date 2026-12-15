using Microsoft.AspNetCore.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

public static class HttpRequestUriExtensions {
    /// <summary>Builds a relative reference including PathBase and the raw query. Does not trust Host/forwarded headers.</summary>
    public static HttpUriReference GetRelativeUriReference(this HttpRequest request) => GetRelativeUriReference(request, HttpInputLimits.Unlimited);
    public static HttpUriReference GetRelativeUriReference(this HttpRequest request, HttpInputLimits limits) {
        Preca.ThrowIfNull(request, static () => new ArgumentNullException(nameof(request))); Preca.ThrowIfNull(limits, static () => new ArgumentNullException(nameof(limits)));
        long rawLength = (request.PathBase.Value?.Length ?? 0L) + (request.Path.Value?.Length ?? 0L) + (request.QueryString.Value?.Length ?? 0L);
        if(!limits.Allows(rawLength, 0)) throw new ArgumentException("URI input exceeds configured limits.", nameof(request));
        return HttpUriReference.ParseEncoded(request.PathBase.Add(request.Path).ToUriComponent() + request.QueryString.ToUriComponent(), limits);
    }
    /// <summary>Reads the original URI query as encoded pairs without interpreting '+' as a space.</summary>
    public static HttpResult<HttpQuery> ReadRawQuery(this HttpRequest request, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(request, static () => new ArgumentNullException(nameof(request)));
        ReadOnlySpan<char> query = request.QueryString.Value.AsSpan();
        return HttpQuery.ReadEncoded((query.Length > 0 && query[0] == '?') ? query[1..] : query, limits);
    }

    /// <summary>Reads the values ASP.NET has already decoded from the query string.</summary>
    public static HttpResult<HttpQuery> ReadDecodedQuery(this HttpRequest request, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(request, static () => new ArgumentNullException(nameof(request)));
        limits ??= HttpInputLimits.Unlimited;
        ReadOnlySpan<char> query = request.QueryString.Value.AsSpan();
        if(!limits.Allows((query.Length > 0 && query[0] == '?') ? query.Length - 1 : query.Length, 0)) {
            return new(HttpParseStatus.LimitExceeded, null);
        }

        return request.Query.ReadDecodedQuery(limits);
    }

    /// <summary>Creates ordinary query pairs from ASP.NET's decoded values, preserving each repeated value separately.</summary>
    public static HttpResult<HttpQuery> ReadDecodedQuery(this IQueryCollection query, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(query, static () => new ArgumentNullException(nameof(query)));
        return HttpQuery.ReadPairs(Pairs(query), limits, QueryKeyComparison.OrdinalIgnoreCase);
    }
    /// <summary>Converts ASP.NET's decoded values, throwing on invalid input or exceeded limits.</summary>
    public static HttpQuery ToHttpQuery(this HttpRequest request, HttpInputLimits? limits = null) => request.ReadDecodedQuery(limits).GetValueOrThrow();
    /// <summary>Converts ASP.NET's decoded values, throwing on invalid input or exceeded limits.</summary>
    public static HttpQuery ToHttpQuery(this IQueryCollection query, HttpInputLimits? limits = null) => query.ReadDecodedQuery(limits).GetValueOrThrow();
    private static IEnumerable<KeyValuePair<string, string?>> Pairs(IQueryCollection query) {
        foreach(var pair in query) {
            if(pair.Value.Count == 0) yield return new(pair.Key, null);
            else for(int i = 0; i < pair.Value.Count; i++) yield return new(pair.Key, pair.Value[i]);
        }
    }
}
