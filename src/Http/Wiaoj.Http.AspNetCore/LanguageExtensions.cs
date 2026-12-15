using Microsoft.AspNetCore.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

public static class LanguageExtensions {
    /// <summary>Selects a language without changing culture, headers, or response status.</summary>
    public static HttpResult<string> NegotiateLanguage(this HttpRequest request, LanguageCatalog languages,
        string? fallback = null, HttpInputLimits? limits = null) {
        Preca.ThrowIfNull(request, static () => new ArgumentNullException(nameof(request)));
        Preca.ThrowIfNull(languages, static () => new ArgumentNullException(nameof(languages)));
        return languages.Negotiate(request.Headers.AcceptLanguage.ToString(), fallback, limits);
    }
}
