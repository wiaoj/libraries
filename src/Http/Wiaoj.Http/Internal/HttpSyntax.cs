namespace Wiaoj.Http.Internal;

// Shared wire grammar. These implementation details are not consumer-facing API.
internal static class HttpSyntax {
    internal const string Wildcard = "*";
    internal const char ListSeparator = ',';
    internal const string ListDelimiter = ", ";
    internal const char ParameterSeparator = ';';
    internal const char Assignment = '=';
    internal const char Quote = '"';
    internal const char Space = ' ';
    internal const string OptionalWhitespace = " \t";
}

internal static class CacheDirectives {
    internal const string Public = "public";
    internal const string Private = "private";
    internal const string NoStore = "no-store";
    internal const string NoCache = "no-cache";
    internal const string MaxAge = "max-age";
    internal const string SharedMaxAge = "s-maxage";
    internal const string StaleWhileRevalidate = "stale-while-revalidate";
    internal const string StaleIfError = "stale-if-error";
    internal const string MustRevalidate = "must-revalidate";
    internal const string Immutable = "immutable";

    internal static bool UsesDeltaSecondsToken(string name) => name is MaxAge or SharedMaxAge or StaleWhileRevalidate or StaleIfError;
}
