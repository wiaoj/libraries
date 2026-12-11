using System.Collections;
using System.Text;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

internal static class LinkParser {
    public static HttpParseStatus TryParse(string? value, out LinkHeader result) => TryParse(value, out result, HttpInputLimits.Unlimited, HttpParseMode.Strict);
    public static HttpParseStatus TryParse(string? value, out LinkHeader result, HttpInputLimits limits, HttpParseMode mode) => TryParseLines([value], out result, limits, mode);
    public static HttpParseStatus TryParseLines(IEnumerable<string?> lines, out LinkHeader result, HttpInputLimits limits, HttpParseMode mode) {
        ArgumentNullException.ThrowIfNull(lines); ArgumentNullException.ThrowIfNull(limits);
        if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        result = LinkHeader.Empty; long characters = 0, items = 0; int invalid = 0, unsupported = 0, ignored = 0;
        InlineBuffer<HttpLink> storage = default; var links = new ValueList<HttpLink>(storage);
        try {
            foreach(string? line in lines) {
                characters += line?.Length ?? 0;
                if(!limits.Allows(characters, items)) return HttpParseStatus.LimitExceeded;
                var scanner = new HeaderListScanner(line, HeaderListSyntax.Link);
                while(scanner.MoveNext()) {
                    if(!limits.Allows(characters, ++items)) return HttpParseStatus.LimitExceeded;
                    var text = scanner.Current.Trim(HttpSyntax.OptionalWhitespace); if(text.IsEmpty) continue;
                    var status = TryItem(text, out var link, out int skippedParameters);
                    if(status == HttpParseStatus.Success) { links.Add(link!); ignored += skippedParameters; }
                    else {
                        if(mode == HttpParseMode.Strict) return status;
                        if(status == HttpParseStatus.Unsupported) unsupported++; else invalid++;
                    }
                }
            }
            result = new(links.AsSpan().ToArray(), invalid, unsupported, ignored); return HttpParseStatus.Success;
        } finally { links.Dispose(); }
    }
    private static HttpParseStatus TryItem(ReadOnlySpan<char> text, out HttpLink? link, out int ignored) {
        link = null; ignored = 0;
        if(text.IsEmpty || text[0] != '<') return HttpParseStatus.Invalid;
        int close = text.IndexOf('>'); if(close < 0) return HttpParseStatus.Invalid;
        string target = text[1..close].ToString(); text = text[(close + 1)..];
        InlineBuffer<LinkParameter> storage = default; var parameters = new ValueList<LinkParameter>(storage);
        try {
            while(!text.IsEmpty) {
                text = text.TrimStart(HttpSyntax.OptionalWhitespace); if(text.IsEmpty) break;
                if(text[0] != ';') return HttpParseStatus.Invalid;
                text = text[1..].TrimStart(HttpSyntax.OptionalWhitespace);
                int end = 0; while(end < text.Length && text[end] is not ('=' or ';' or ' ' or '\t')) end++;
                if(end == 0 || !VaryList.IsValidFieldName(text[..end])) return HttpParseStatus.Invalid;
                string name = text[..end].ToString(); text = text[end..].TrimStart(HttpSyntax.OptionalWhitespace);
                if(name.EndsWith('*')) return HttpParseStatus.Unsupported;
                string? value = null;
                if(!text.IsEmpty && text[0] == '=') {
                    text = text[1..].TrimStart(HttpSyntax.OptionalWhitespace);
                    if(text.IsEmpty) return HttpParseStatus.Invalid;
                    if(text[0] == '"') {
                        var builder = new StringBuilder(); bool closed = false; int i = 1;
                        for(; i < text.Length; i++) {
                            char c = text[i];
                            if(c == '"') { closed = true; i++; break; }
                            if(c == '\\') { if(++i >= text.Length) return HttpParseStatus.Invalid; c = text[i]; }
                            if(c < ' ' && c != '\t' || c == '\x7f') return HttpParseStatus.Invalid;
                            if(c == '\t' || c > '~') return HttpParseStatus.Unsupported;
                            builder.Append(c);
                        }
                        if(!closed) return HttpParseStatus.Invalid;
                        value = builder.ToString(); text = text[i..];
                    } else {
                        end = 0; while(end < text.Length && text[end] is not (';' or ' ' or '\t')) end++;
                        if(end == 0 || !VaryList.IsValidFieldName(text[..end])) return HttpParseStatus.Invalid;
                        value = text[..end].ToString(); text = text[end..];
                    }
                }
                bool duplicate = false;
                if(HttpLink.IsSingleton(name)) foreach(var previous in parameters.AsSpan()) if(previous.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { duplicate = true; break; }
                if(duplicate) ignored++; else parameters.Add(new(name, value));
            }
            link = HttpLink.Create(target, parameters.AsSpan()); return HttpParseStatus.Success;
        } catch(ArgumentException) { return HttpParseStatus.Invalid; }
        catch(FormatException) { return HttpParseStatus.Invalid; }
        finally { parameters.Dispose(); }
    }
}
