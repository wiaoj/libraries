namespace Wiaoj.Http.Internal;

// BCL client integration cannot depend on ASP.NET Core HeaderNames.
internal static class RequestHeaderNames {
    internal const string AcceptLanguage = "Accept-Language";
    internal const string IfMatch = "If-Match";
    internal const string IfNoneMatch = "If-None-Match";
    internal const string IfUnmodifiedSince = "If-Unmodified-Since";
    internal const string IfModifiedSince = "If-Modified-Since";
}
