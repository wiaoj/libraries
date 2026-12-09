using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>Immutable ordered links used for both reading and writing. Empty means a present-empty list.</summary>
public sealed class LinkHeader : IReadOnlyList<HttpLink> {
    public const string RelFirst = "first", RelNext = "next", RelPrev = "prev", RelLast = "last";
    private readonly HttpLink[] _links;
    private readonly string _formatted;
    internal int InvalidItems { get; }
    internal int UnsupportedItems { get; }
    internal int IgnoredParameters { get; }
    internal LinkHeader(HttpLink[] links, int invalid, int unsupported, int ignored) {
        _links = links; InvalidItems = invalid; UnsupportedItems = unsupported; IgnoredParameters = ignored;
        int length = Math.Max(0, links.Length - 1) * 2;
        foreach(var link in links) length = checked(length + link.GetFormattedLength());
        _formatted = string.Create(length, links, static (output, values) => {
            int offset = 0;
            foreach(var link in values) {
                if(offset > 0) { output[offset++] = ','; output[offset++] = ' '; }
                link.TryFormat(output[offset..], out int written); offset += written;
            }
        });
    }
    public static LinkHeader Empty { get; } = new([], 0, 0, 0);
    public static LinkHeader Create(params ReadOnlySpan<HttpLink> links) => Create(HttpInputLimits.Unlimited, links);
    public static LinkHeader Create(HttpInputLimits limits, params ReadOnlySpan<HttpLink> links) {
        ArgumentNullException.ThrowIfNull(limits);
        long length = Math.Max(0, links.Length - 1L) * 2;
        foreach(var link in links) { ArgumentNullException.ThrowIfNull(link); length += link.GetFormattedLength(); }
        if(length > int.MaxValue || !limits.Allows(length, links.Length)) throw new ArgumentException("Link output exceeds configured limits.", nameof(links));
        return links.IsEmpty ? Empty : new(links.ToArray(), 0, 0, 0);
    }
    public static LinkHeader Parse(string text, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) => Read(text, limits, mode).GetValueOrThrow();
    public static bool TryParse(string text, [NotNullWhen(true)] out LinkHeader? value, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        Read(text, limits, mode).TryGetValue(out value);
    public static HttpResult<LinkHeader> Read(string? text, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) =>
        ReadLines(text is null ? null : new[] { text }, limits, mode);
    internal static HttpResult<LinkHeader> ReadLines(IEnumerable<string?>? lines, HttpInputLimits? limits = null, HttpParseMode mode = HttpParseMode.Strict) {
        if(lines is null) return new HttpAbsent();
        var status = LinkParser.TryParseLines(lines, out var value, limits ?? HttpInputLimits.Unlimited, mode);
        return new(status, value, status == HttpParseStatus.Success ? new(value.InvalidItems, value.UnsupportedItems, value.IgnoredParameters) : default);
    }
    public int Count => _links.Length;
    public HttpLink this[int index] => _links[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<HttpLink> GetEnumerator() => ((IEnumerable<HttpLink>)_links).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Direct formatting avoids constructing link objects on repeated paging paths.
    public static string? BuildPaging(string? nextUri, string? previousUri) => LinkFormatting.BuildPaging(nextUri, previousUri);
    public static string? BuildPaging(string? firstUri, string? previousUri, string? nextUri, string? lastUri) => LinkFormatting.BuildPaging(firstUri, previousUri, nextUri, lastUri);
    public static string Format(string uri, string rel) => LinkFormatting.Format(uri, rel);
    public static int GetFormattedLength(string uri, string rel) => LinkFormatting.GetFormattedLength(uri, rel);
    public static bool TryFormat(string uri, string rel, Span<char> destination, out int charsWritten) => LinkFormatting.TryFormat(uri, rel, destination, out charsWritten);
    public static bool TryFormatPaging(string? firstUri, string? previousUri, string? nextUri, string? lastUri, Span<char> destination, out int charsWritten) =>
        LinkFormatting.TryFormatPaging(firstUri, previousUri, nextUri, lastUri, destination, out charsWritten);
}
