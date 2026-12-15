using Microsoft.AspNetCore.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Reports request header facts without establishing trust or authorization.</summary>
public static class RequestSecurityHeaderExtensions {
    public static HttpResult<HttpOrigin> ReadOrigin(this IHeaderDictionary headers, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        return HttpOrigin.Read(headers.TryGetValue("Origin", out var values) ? (IEnumerable<string?>)values : null, limits);
    }

    /// <summary>Reports header presence only, including when the field value is empty.</summary>
    public static bool HasForwardingHeaders(this IHeaderDictionary headers) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        return headers.ContainsKey("Forwarded") || headers.ContainsKey("X-Forwarded-For");
    }
}
