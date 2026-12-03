#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.AspNetCore.Http;
#pragma warning restore IDE0130

using System.Diagnostics.CodeAnalysis;
using Wiaoj.Http;

public static class RequestLanguageExtensions {
    /// <summary>Selects a supported language from Accept-Language and the caller's fallback.</summary>
    /// <remarks>Does not change the request culture, status code, or response headers.</remarks>
    public static bool TryNegotiateLanguage(this HttpRequest request, IReadOnlyCollection<string> supportedLanguages,
        string? fallbackLanguage, [NotNullWhen(true)] out string? language) =>
        NegotiateLanguage(request, supportedLanguages, fallbackLanguage, HttpInputLimits.Unlimited, out language)
            == HttpParseStatus.Success && language is not null;

    /// <summary>Returns Success with a null language when no candidate is acceptable, or LimitExceeded when parsing was bounded.</summary>
    public static HttpParseStatus NegotiateLanguage(this HttpRequest request, IReadOnlyCollection<string> supportedLanguages,
        string? fallbackLanguage, HttpInputLimits limits, out string? language) {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(supportedLanguages);
        var status = AcceptLanguageHeader.TryParse(request.Headers.AcceptLanguage.ToString().AsSpan(), out var ranges, limits);
        language = status == HttpParseStatus.Success
            && LanguageMatcher.TryNegotiate(ranges, supportedLanguages, fallbackLanguage, out var match) ? match : null;
        return status;
    }
}
