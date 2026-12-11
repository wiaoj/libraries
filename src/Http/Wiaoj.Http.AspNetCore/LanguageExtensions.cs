using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

public static class LanguageExtensions {
    /// <summary>Selects a language without changing culture, headers, or response status.</summary>
    public static HttpResult<string> NegotiateLanguage(this HttpRequest request, LanguageCatalog languages,
        string? fallback = null, HttpInputLimits? limits = null) {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(languages);
        return languages.Negotiate(request.Headers.AcceptLanguage.ToString(), fallback, limits);
    }
}
