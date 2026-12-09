using System.Globalization;

namespace Wiaoj.Http;

/// <summary>Immutable conditional headers. Typed With methods validate values; FromHeaders preserves raw input for RFC evaluation.</summary>
public readonly struct HttpPreconditions : IPreconditionHeaders {
    private readonly RequestPreconditions _headers;
    private HttpPreconditions(RequestPreconditions headers) { _headers = headers; }
    /// <summary>Captures single raw field values without losing present-empty or malformed input. Use a transport view for repeated lines.</summary>
    public static HttpPreconditions FromHeaders(string? ifMatch = null, string? ifNoneMatch = null,
        string? ifUnmodifiedSince = null, string? ifModifiedSince = null) =>
        new(new RequestPreconditions(ifMatch, ifNoneMatch, ifUnmodifiedSince, ifModifiedSince));

    public HttpPreconditionEvaluation Evaluate(System.Net.Http.HttpMethod method, HttpRepresentation representation,
        HttpPreconditionOptions? options = null) => Evaluate(this, method, representation, options);

    public static HttpPreconditionEvaluation Evaluate<THeaders>(in THeaders headers, System.Net.Http.HttpMethod method,
        HttpRepresentation representation, HttpPreconditionOptions? options = null) where THeaders : IPreconditionHeaders {
        ArgumentNullException.ThrowIfNull(method);
        var classification = method == System.Net.Http.HttpMethod.Get || method == System.Net.Http.HttpMethod.Head
            ? PreconditionMethod.GetOrHead : method.Method.Equals("QUERY", StringComparison.OrdinalIgnoreCase)
                ? PreconditionMethod.Query : PreconditionMethod.Other;
        var facts = new PreconditionFacts(classification, representation.Exists,
            new RepresentationValidators { EntityTag = representation.EntityTag ?? default, LastModified = representation.LastModified });
        var status = PreconditionEvaluator.TryEvaluate(headers, facts, options ?? HttpPreconditionOptions.Default, out var result);
        return new(status == HttpReadStatus.LimitExceeded ? HttpPreconditionOutcome.LimitExceeded : result);
    }

    public static HttpPreconditions Empty => default;
    public HttpPreconditions WithIfMatch(EntityTagCondition condition) {
        ArgumentNullException.ThrowIfNull(condition);
        return new(_headers with { IfMatch = condition.ToString() });
    }
    public HttpPreconditions WithIfNoneMatch(EntityTagCondition condition) {
        ArgumentNullException.ThrowIfNull(condition);
        return new(_headers with { IfNoneMatch = condition.ToString() });
    }
    public HttpPreconditions WithIfUnmodifiedSince(DateTimeOffset date) => new(_headers with { IfUnmodifiedSince = FormatDate(date) });
    public HttpPreconditions WithIfModifiedSince(DateTimeOffset date) => new(_headers with { IfModifiedSince = FormatDate(date) });
    public HttpPreconditions WithoutIfMatch() => new(_headers with { IfMatch = null });
    public HttpPreconditions WithoutIfNoneMatch() => new(_headers with { IfNoneMatch = null });
    public HttpPreconditions WithoutIfUnmodifiedSince() => new(_headers with { IfUnmodifiedSince = null });
    public HttpPreconditions WithoutIfModifiedSince() => new(_headers with { IfModifiedSince = null });
    private static string FormatDate(DateTimeOffset date) => date.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);
    internal RequestPreconditions ToRaw() => _headers;
    public int GetCount(PreconditionHeader header) => _headers.GetCount(header);
    public string? GetValue(PreconditionHeader header, int index) => _headers.GetValue(header, index);
}
