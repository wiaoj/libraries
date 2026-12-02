using System.Globalization;

namespace Wiaoj.Http;

/// <summary>Immutable validated request headers. Build with With methods; default has no headers.
/// Raw RequestPreconditions remains the reader model and retains present-empty/malformed inputs.</summary>
public readonly struct RequestPreconditionSet : IPreconditionHeaders {
    private readonly RequestPreconditions _headers;
    private RequestPreconditionSet(RequestPreconditions headers) { _headers = headers; }
    public static RequestPreconditionSet Empty => default;
    public RequestPreconditionSet WithIfMatch(EntityTagCondition condition) {
        ArgumentNullException.ThrowIfNull(condition);
        return new(_headers with { IfMatch = condition.ToString() });
    }
    public RequestPreconditionSet WithIfNoneMatch(EntityTagCondition condition) {
        ArgumentNullException.ThrowIfNull(condition);
        return new(_headers with { IfNoneMatch = condition.ToString() });
    }
    public RequestPreconditionSet WithIfUnmodifiedSince(DateTimeOffset date) => new(_headers with { IfUnmodifiedSince = FormatDate(date) });
    public RequestPreconditionSet WithIfModifiedSince(DateTimeOffset date) => new(_headers with { IfModifiedSince = FormatDate(date) });
    public RequestPreconditionSet WithoutIfMatch() => new(_headers with { IfMatch = null });
    public RequestPreconditionSet WithoutIfNoneMatch() => new(_headers with { IfNoneMatch = null });
    public RequestPreconditionSet WithoutIfUnmodifiedSince() => new(_headers with { IfUnmodifiedSince = null });
    public RequestPreconditionSet WithoutIfModifiedSince() => new(_headers with { IfModifiedSince = null });
    private static string FormatDate(DateTimeOffset date) => date.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);
    public RequestPreconditions ToRaw() => _headers;
    public int GetCount(PreconditionHeader header) => _headers.GetCount(header);
    public string? GetValue(PreconditionHeader header, int index) => _headers.GetValue(header, index);
}
