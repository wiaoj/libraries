using System.Collections;
using System.Globalization;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

internal sealed class CacheControlReadResult : IReadOnlyList<CacheDirective> {
    private readonly CacheDirective[] _directives;
    private readonly string _formatted;
    internal CacheControlReadResult(CacheDirective[] directives) {
        _directives = directives;
        int length = Math.Max(0, directives.Length - 1) * HttpSyntax.ListDelimiter.Length;
        foreach(var directive in directives) length = checked(length + directive.GetFormattedLength());
        _formatted = string.Create(length, directives, static (output, values) => {
            int offset = 0;
            for(int i = 0; i < values.Length; i++) {
                if(i > 0) { HttpSyntax.ListDelimiter.AsSpan().CopyTo(output[offset..]); offset += HttpSyntax.ListDelimiter.Length; }
                values[i].Write(output, ref offset);
            }
        });
    }
    public static CacheControlReadResult Empty { get; } = new([]);
    /// <summary>Projects only when every directive is representable. Unknown/field-qualified/large durations are Unsupported.</summary>
    public HttpParseStatus TryGetPolicy(out CacheControl policy) {
        policy = default; var value = new CacheControl();
        foreach(var directive in _directives) {
            string? text = directive.Value;
            switch(directive.Name) {
                case CacheDirectives.Public: value = value with { Visibility = CacheVisibility.Public }; break;
                case CacheDirectives.Private: if(text is not null) return HttpParseStatus.Unsupported; value = value with { Visibility = CacheVisibility.Private }; break;
                case CacheDirectives.NoCache: if(text is not null) return HttpParseStatus.Unsupported; value = value with { NoCache = true }; break;
                case CacheDirectives.NoStore: value = value with { NoStore = true }; break;
                case CacheDirectives.MustRevalidate: value = value with { MustRevalidate = true }; break;
                case CacheDirectives.Immutable: value = value with { Immutable = true }; break;
                case CacheDirectives.MaxAge: case CacheDirectives.SharedMaxAge: case CacheDirectives.StaleWhileRevalidate: case CacheDirectives.StaleIfError:
                    if(!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)) return HttpParseStatus.Unsupported;
                    value = directive.Name switch {
                        CacheDirectives.MaxAge => value with { MaxAge = seconds }, CacheDirectives.SharedMaxAge => value with { SharedMaxAge = seconds },
                        CacheDirectives.StaleWhileRevalidate => value with { StaleWhileRevalidate = seconds }, _ => value with { StaleIfError = seconds }
                    }; break;
                default: return HttpParseStatus.Unsupported;
            }
        }
        policy = value; return HttpParseStatus.Success;
    }
    public int Count => _directives.Length;
    public CacheDirective this[int index] => _directives[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<CacheDirective> GetEnumerator() => ((IEnumerable<CacheDirective>)_directives).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal static class CacheControlParser {
    public static HttpParseStatus TryParse(string? value, out CacheControlReadResult result) => TryParseLines([value], out result, HttpInputLimits.Unlimited);
    public static HttpParseStatus TryParseLines(IEnumerable<string?> lines, out CacheControlReadResult result, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(lines); ArgumentNullException.ThrowIfNull(limits);
        result = CacheControlReadResult.Empty; long characters = 0, items = 0;
        InlineBuffer<CacheDirective> storage = default; var directives = new ValueList<CacheDirective>(storage);
        try {
            foreach(string? line in lines) {
                characters += line?.Length ?? 0;
                if(!limits.Allows(characters, items)) return HttpParseStatus.LimitExceeded;
                var scanner = new HeaderListScanner(line, HeaderListSyntax.Quoted);
                while(scanner.MoveNext()) {
                    if(!limits.Allows(characters, ++items)) return HttpParseStatus.LimitExceeded;
                    var text = scanner.Current.Trim(HttpSyntax.OptionalWhitespace); if(text.IsEmpty) continue;
                    int equals = text.IndexOf('='); var nameText = (equals < 0 ? text : text[..equals]).Trim(HttpSyntax.OptionalWhitespace);
                    if(!VaryList.IsValidFieldName(nameText)) return HttpParseStatus.Invalid;
                    string name = nameText.ToString().ToLowerInvariant(); string? value = null;
                    if(equals >= 0) {
                        var argument = text[(equals + 1)..].Trim(HttpSyntax.OptionalWhitespace);
                        if(argument.IsEmpty) return HttpParseStatus.Invalid;
                        if(argument[0] == '"') {
                            var status = HeaderQuotedString.TryRead(argument, out string decoded, out int consumed);
                            if(status != HttpParseStatus.Success) return status;
                            if(consumed != argument.Length) return HttpParseStatus.Invalid; value = decoded;
                        } else { if(!VaryList.IsValidFieldName(argument)) return HttpParseStatus.Invalid; value = argument.ToString(); }
                    }
                    if(IsKnown(name)) {
                        foreach(var previous in directives.AsSpan()) if(previous.Name == name) return HttpParseStatus.Invalid;
                        if(CacheDirectives.UsesDeltaSecondsToken(name)) { if(!CacheDirective.IsDeltaSeconds(value)) return HttpParseStatus.Invalid; }
                        else if(name is CacheDirectives.Private or CacheDirectives.NoCache) { if(value is not null) { try { if(VaryList.Parse(value).Count == 0) return HttpParseStatus.Invalid; } catch(ArgumentException) { return HttpParseStatus.Invalid; } } }
                        else if(value is not null) return HttpParseStatus.Invalid;
                        if(name is CacheDirectives.Public or CacheDirectives.Private) foreach(var previous in directives.AsSpan()) if(previous.Name is CacheDirectives.Public or CacheDirectives.Private) return HttpParseStatus.Invalid;
                    }
                    directives.Add(new(name, value));
                }
            }
            result = new(directives.AsSpan().ToArray()); return HttpParseStatus.Success;
        } catch(OverflowException) { return HttpParseStatus.LimitExceeded; }
        finally { directives.Dispose(); }
    }
    private static bool IsKnown(string name) => CacheDirectives.UsesDeltaSecondsToken(name) || name is CacheDirectives.Public or CacheDirectives.Private or CacheDirectives.NoCache or CacheDirectives.NoStore or CacheDirectives.MustRevalidate or CacheDirectives.Immutable;
}
