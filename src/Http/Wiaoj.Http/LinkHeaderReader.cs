using System.Collections;
using System.Text;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

public sealed class LinkReadResult : IReadOnlyList<HttpLink> {
    private readonly HttpLink[] _links;
    internal LinkReadResult(HttpLink[] links, int invalid, int unsupported, int ignored) { _links = links; InvalidItems = invalid; UnsupportedItems = unsupported; IgnoredParameters = ignored; }
    public static LinkReadResult Empty { get; } = new([], 0, 0, 0);
    public int InvalidItems { get; }
    public int UnsupportedItems { get; }
    public int IgnoredParameters { get; }
    public int Count => _links.Length;
    public HttpLink this[int index] => _links[index];
    public IEnumerator<HttpLink> GetEnumerator() => ((IEnumerable<HttpLink>)_links).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class LinkHeaderReader {
    public static HttpValueParseStatus TryParse(string? value, out LinkReadResult result) => TryParse(value, out result, HttpInputLimits.Unlimited, HttpParseMode.Strict);
    public static HttpValueParseStatus TryParse(string? value, out LinkReadResult result, HttpInputLimits limits, HttpParseMode mode) => TryParseLines([value], out result, limits, mode);
    public static HttpValueParseStatus TryParseLines(IEnumerable<string?> lines, out LinkReadResult result, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(lines); ArgumentNullException.ThrowIfNull(limits);
        if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        result = LinkReadResult.Empty; long characters = 0, items = 0; int invalid = 0, unsupported = 0, ignored = 0;
        InlineBuffer<HttpLink> storage = default; var links = new ValueList<HttpLink>(storage);
        try {
            foreach(string? line in lines) {
                characters += line?.Length ?? 0;
                if(!limits.Allows(characters, items)) return HttpValueParseStatus.LimitExceeded;
                var scanner = new HeaderListScanner(line, HeaderListSyntax.Link);
                while(scanner.MoveNext()) {
                    if(!limits.Allows(characters, ++items)) return HttpValueParseStatus.LimitExceeded;
                    var text = scanner.Current.Trim(HttpSyntax.OptionalWhitespace); if(text.IsEmpty) continue;
                    var status = TryItem(text, out var link, out int skippedParameters);
                    if(status == HttpValueParseStatus.Success) { links.Add(link!); ignored += skippedParameters; }
                    else {
                        if(mode == HttpParseMode.Strict) return status;
                        if(status == HttpValueParseStatus.Unsupported) unsupported++; else invalid++;
                    }
                }
            }
            result = new(links.AsSpan().ToArray(), invalid, unsupported, ignored); return HttpValueParseStatus.Success;
        } finally { links.Dispose(); }
    }
    private static HttpValueParseStatus TryItem(ReadOnlySpan<char> text, out HttpLink? link, out int ignored) {
        link = null; ignored = 0;
        if(text.IsEmpty || text[0] != '<') return HttpValueParseStatus.Invalid;
        int close = text.IndexOf('>'); if(close < 0) return HttpValueParseStatus.Invalid;
        string target = text[1..close].ToString(); text = text[(close + 1)..];
        InlineBuffer<LinkParameter> storage = default; var parameters = new ValueList<LinkParameter>(storage);
        try {
            while(!text.IsEmpty) {
                text = text.TrimStart(HttpSyntax.OptionalWhitespace); if(text.IsEmpty) break;
                if(text[0] != ';') return HttpValueParseStatus.Invalid;
                text = text[1..].TrimStart(HttpSyntax.OptionalWhitespace);
                int end = 0; while(end < text.Length && text[end] is not ('=' or ';' or ' ' or '\t')) end++;
                if(end == 0 || !VaryList.IsValidFieldName(text[..end])) return HttpValueParseStatus.Invalid;
                string name = text[..end].ToString(); text = text[end..].TrimStart(HttpSyntax.OptionalWhitespace);
                if(name.EndsWith('*')) return HttpValueParseStatus.Unsupported;
                string? value = null;
                if(!text.IsEmpty && text[0] == '=') {
                    text = text[1..].TrimStart(HttpSyntax.OptionalWhitespace);
                    if(text.IsEmpty) return HttpValueParseStatus.Invalid;
                    if(text[0] == '"') {
                        var builder = new StringBuilder(); bool closed = false; int i = 1;
                        for(; i < text.Length; i++) {
                            char c = text[i];
                            if(c == '"') { closed = true; i++; break; }
                            if(c == '\\') { if(++i >= text.Length) return HttpValueParseStatus.Invalid; c = text[i]; }
                            if(c < ' ' && c != '\t' || c == '\x7f') return HttpValueParseStatus.Invalid;
                            if(c == '\t' || c > '~') return HttpValueParseStatus.Unsupported;
                            builder.Append(c);
                        }
                        if(!closed) return HttpValueParseStatus.Invalid;
                        value = builder.ToString(); text = text[i..];
                    } else {
                        end = 0; while(end < text.Length && text[end] is not (';' or ' ' or '\t')) end++;
                        if(end == 0 || !VaryList.IsValidFieldName(text[..end])) return HttpValueParseStatus.Invalid;
                        value = text[..end].ToString(); text = text[end..];
                    }
                }
                bool duplicate = false;
                if(HttpLink.IsSingleton(name)) foreach(var previous in parameters.AsSpan()) if(previous.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { duplicate = true; break; }
                if(duplicate) ignored++; else parameters.Add(new(name, value));
            }
            link = HttpLink.Create(target, parameters.AsSpan()); return HttpValueParseStatus.Success;
        } catch(ArgumentException) { return HttpValueParseStatus.Invalid; }
        catch(FormatException) { return HttpValueParseStatus.Invalid; }
        finally { parameters.Dispose(); }
    }
}
