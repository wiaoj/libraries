using Microsoft.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>A snapshot retaining raw header lines and present-empty fields. Default has no headers.</summary>
public readonly struct AspNetPreconditionHeaders : IPreconditionHeaders {
    private const int MatchPresent = 1 << (int)PreconditionHeader.IfMatch;
    private const int NonePresent = 1 << (int)PreconditionHeader.IfNoneMatch;
    private const int UnmodifiedPresent = 1 << (int)PreconditionHeader.IfUnmodifiedSince;
    private const int ModifiedPresent = 1 << (int)PreconditionHeader.IfModifiedSince;
    private readonly StringValues _match, _none, _unmodified, _modified;
    private readonly int _present;
    public AspNetPreconditionHeaders(IHeaderDictionary headers) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        if(headers.TryGetValue(HeaderNames.IfMatch, out _match)) _present |= MatchPresent;
        if(headers.TryGetValue(HeaderNames.IfNoneMatch, out _none)) _present |= NonePresent;
        if(headers.TryGetValue(HeaderNames.IfUnmodifiedSince, out _unmodified)) _present |= UnmodifiedPresent;
        if(headers.TryGetValue(HeaderNames.IfModifiedSince, out _modified)) _present |= ModifiedPresent;
    }
    public int GetCount(PreconditionHeader header) {
        var values = Values(header);
        return (_present & (1 << (int)header)) == 0 ? 0 : Math.Max(1, values.Count);
    }
    public string? GetValue(PreconditionHeader header, int index) {
        if((uint)index >= (uint)GetCount(header)) throw new ArgumentOutOfRangeException(nameof(index));
        var values = Values(header);
        return values.Count == 0 && index == 0 ? string.Empty : values[index];
    }
    private StringValues Values(PreconditionHeader header) => header switch {
        PreconditionHeader.IfMatch => _match, PreconditionHeader.IfNoneMatch => _none,
        PreconditionHeader.IfUnmodifiedSince => _unmodified, PreconditionHeader.IfModifiedSince => _modified,
        _ => throw new ArgumentOutOfRangeException(nameof(header))
    };
}
