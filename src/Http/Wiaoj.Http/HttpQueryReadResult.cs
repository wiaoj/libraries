namespace Wiaoj.Http;

/// <summary>Either a decoded query, a malformed RFC 3986 component, or a configured limit violation.</summary>
public union HttpQueryReadResult(HttpQuery, InvalidQueryEncoding, QueryLimitExceeded);

/// <summary>The query contains invalid percent escapes, UTF-8, or UTF-16.</summary>
public sealed class InvalidQueryEncoding {
    private InvalidQueryEncoding() { }
    internal static InvalidQueryEncoding Instance { get; } = new();
}

/// <summary>The query violates a configured input, item, or formatted output limit.</summary>
public sealed class QueryLimitExceeded {
    private QueryLimitExceeded() { }
    internal static QueryLimitExceeded Instance { get; } = new();
}
