using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Typed transport adapters. Set replaces; AppendVary merges; AppendLink appends validated links.</summary>
public static class TypedHeaderExtensions {
    public static void SetEntityTag(this IHeaderDictionary headers, EntityTag value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        string formatted = value.ToString();
        headers.ETag = formatted;
    }
    public static void SetCacheControl(this IHeaderDictionary headers, CacheControl value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        string formatted = value.ToString();
        if(formatted.Length == 0) headers.Remove(HeaderNames.CacheControl);
        else headers.CacheControl = formatted;
    }
    public static void SetVary(this IHeaderDictionary headers, VaryList value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        if(value.Count == 0) headers.Remove(HeaderNames.Vary);
        else headers.Vary = value.ToString();
    }
    public static void AppendVary(this IHeaderDictionary headers, VaryList value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.AppendVary(value.AsSpan());
    }
    public static void SetLink(this IHeaderDictionary headers, LinkHeader value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.Link = value.ToString();
    }
    public static void AppendLink(this IHeaderDictionary headers, LinkHeader value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.Append(HeaderNames.Link, value.ToString());
    }
    public static void SetLink(this IHeaderDictionary headers, HttpLink value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.Link = value.ToString();
    }
    public static void AppendLink(this IHeaderDictionary headers, HttpLink value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.Append(HeaderNames.Link, value.ToString());
    }
    public static void SetAcceptLanguage(this IHeaderDictionary headers, AcceptLanguage value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.AcceptLanguage = value.ToString();
    }
    public static void SetIfMatch(this IHeaderDictionary headers, EntityTagCondition value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.IfMatch = value.ToString();
    }
    public static void SetIfNoneMatch(this IHeaderDictionary headers, EntityTagCondition value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
        headers.IfNoneMatch = value.ToString();
    }
    /// <summary>Replaces all four fields, including removal of fields absent from the supplied set.</summary>
    public static void SetPreconditions(this IHeaderDictionary headers, HttpPreconditions value) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        var raw = value.ToValidatedRaw();
        Replace(headers, HeaderNames.IfMatch, raw.IfMatch);
        Replace(headers, HeaderNames.IfNoneMatch, raw.IfNoneMatch);
        Replace(headers, HeaderNames.IfUnmodifiedSince, raw.IfUnmodifiedSince);
        Replace(headers, HeaderNames.IfModifiedSince, raw.IfModifiedSince);
    }
    /// <summary>Snapshots raw lines without combining them or turning present-empty fields into absence.</summary>
    public static AspNetPreconditionHeaders ReadPreconditions(this IHeaderDictionary headers) {
        Preca.ThrowIfNull(headers, static () => new ArgumentNullException(nameof(headers)));
        return new(headers);
    }
    private static void Replace(IHeaderDictionary headers, string name, string? value) {
        if(value is null) headers.Remove(name);
        else headers[name] = value;
    }
}
