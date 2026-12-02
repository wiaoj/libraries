using System.Collections;
using System.Globalization;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>A response cache directive. Unknown extensions and field-qualified directives retain their values.</summary>
public readonly struct CacheDirective {
    private readonly string? _name;
    public string Name => _name ?? string.Empty;
    public string? Value { get; }
    public bool IsEmpty => _name is null;
    public CacheDirective(string name, string? value) {
        ArgumentNullException.ThrowIfNull(name);
        if(!VaryList.IsValidFieldName(name)) throw new ArgumentException("Invalid cache directive name.", nameof(name));
        string normalizedName = name.ToLowerInvariant();
        if(UsesDeltaSecondsToken(normalizedName)) {
            if(!IsDeltaSeconds(value)) throw new ArgumentException("Cache duration must contain only ASCII digits.", nameof(value));
        } else if(value is not null) {
            foreach(char c in value) if(c < ' ' || c > '~') throw new ArgumentException("Directive values must be printable ASCII.", nameof(value));
        }
        _name = normalizedName; Value = value;
    }
    private static bool UsesDeltaSecondsToken(string name) => name is CacheDirectives.MaxAge or CacheDirectives.SharedMaxAge;
    internal static bool IsDeltaSeconds(string? value) {
        if(string.IsNullOrEmpty(value)) return false;
        foreach(char c in value) if(!char.IsAsciiDigit(c)) return false;
        return true;
    }
    internal int GetFormattedLength() {
        if(IsEmpty) throw new ArgumentException("A default cache directive is invalid.");
        long length = Name.Length;
        if(Value is { } value) {
            length += value.Length + 1L;
            if(!UsesDeltaSecondsToken(Name)) {
                length += 2; foreach(char c in value) if(c is '"' or '\\') length++;
            }
        }
        return checked((int)length);
    }
    internal void Write(Span<char> output, ref int offset) {
        Name.AsSpan().CopyTo(output[offset..]); offset += Name.Length;
        if(Value is not { } value) return;
        output[offset++] = '=';
        if(UsesDeltaSecondsToken(Name)) {
            value.AsSpan().CopyTo(output[offset..]); offset += value.Length;
            return;
        }
        output[offset++] = '"';
        foreach(char c in value) { if(c is '"' or '\\') output[offset++] = '\\'; output[offset++] = c; }
        output[offset++] = '"';
    }
}

public sealed class CacheControlReadResult : IReadOnlyList<CacheDirective> {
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
    public HttpValueParseStatus TryGetPolicy(out CacheControl policy) {
        policy = default; var value = new CacheControl();
        foreach(var directive in _directives) {
            string? text = directive.Value;
            switch(directive.Name) {
                case CacheDirectives.Public: value = value with { Visibility = CacheVisibility.Public }; break;
                case CacheDirectives.Private: if(text is not null) return HttpValueParseStatus.Unsupported; value = value with { Visibility = CacheVisibility.Private }; break;
                case CacheDirectives.NoCache: if(text is not null) return HttpValueParseStatus.Unsupported; value = value with { NoCache = true }; break;
                case CacheDirectives.NoStore: value = value with { NoStore = true }; break;
                case CacheDirectives.MustRevalidate: value = value with { MustRevalidate = true }; break;
                case CacheDirectives.Immutable: value = value with { Immutable = true }; break;
                case CacheDirectives.MaxAge: case CacheDirectives.SharedMaxAge: case CacheDirectives.StaleWhileRevalidate: case CacheDirectives.StaleIfError:
                    if(!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds)) return HttpValueParseStatus.Unsupported;
                    value = directive.Name switch {
                        CacheDirectives.MaxAge => value with { MaxAge = seconds }, CacheDirectives.SharedMaxAge => value with { SharedMaxAge = seconds },
                        CacheDirectives.StaleWhileRevalidate => value with { StaleWhileRevalidate = seconds }, _ => value with { StaleIfError = seconds }
                    }; break;
                default: return HttpValueParseStatus.Unsupported;
            }
        }
        policy = value; return HttpValueParseStatus.Success;
    }
    public int Count => _directives.Length;
    public CacheDirective this[int index] => _directives[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<CacheDirective> GetEnumerator() => ((IEnumerable<CacheDirective>)_directives).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

public static class CacheControlHeaderReader {
    public static HttpValueParseStatus TryParse(string? value, out CacheControlReadResult result) => TryParseLines([value], out result, HttpInputLimits.Unlimited);
    public static HttpValueParseStatus TryParseLines(IEnumerable<string?> lines, out CacheControlReadResult result, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(lines); ArgumentNullException.ThrowIfNull(limits);
        result = CacheControlReadResult.Empty; long characters = 0, items = 0;
        InlineBuffer<CacheDirective> storage = default; var directives = new ValueList<CacheDirective>(storage);
        try {
            foreach(string? line in lines) {
                characters += line?.Length ?? 0;
                if(!limits.Allows(characters, items)) return HttpValueParseStatus.LimitExceeded;
                var scanner = new HeaderListScanner(line, HeaderListSyntax.Quoted);
                while(scanner.MoveNext()) {
                    if(!limits.Allows(characters, ++items)) return HttpValueParseStatus.LimitExceeded;
                    var text = scanner.Current.Trim(HttpSyntax.OptionalWhitespace); if(text.IsEmpty) continue;
                    int equals = text.IndexOf('='); var nameText = (equals < 0 ? text : text[..equals]).Trim(HttpSyntax.OptionalWhitespace);
                    if(!VaryList.IsValidFieldName(nameText)) return HttpValueParseStatus.Invalid;
                    string name = nameText.ToString().ToLowerInvariant(); string? value = null;
                    if(equals >= 0) {
                        var argument = text[(equals + 1)..].Trim(HttpSyntax.OptionalWhitespace);
                        if(argument.IsEmpty) return HttpValueParseStatus.Invalid;
                        if(argument[0] == '"') {
                            var status = HeaderQuotedString.TryRead(argument, out string decoded, out int consumed);
                            if(status != HttpValueParseStatus.Success) return status;
                            if(consumed != argument.Length) return HttpValueParseStatus.Invalid; value = decoded;
                        } else { if(!VaryList.IsValidFieldName(argument)) return HttpValueParseStatus.Invalid; value = argument.ToString(); }
                    }
                    if(IsKnown(name)) {
                        foreach(var previous in directives.AsSpan()) if(previous.Name == name) return HttpValueParseStatus.Invalid;
                        if(IsDuration(name)) { if(!CacheDirective.IsDeltaSeconds(value)) return HttpValueParseStatus.Invalid; }
                        else if(name is CacheDirectives.Private or CacheDirectives.NoCache) { if(value is not null) { try { if(VaryList.Parse(value).Count == 0) return HttpValueParseStatus.Invalid; } catch(ArgumentException) { return HttpValueParseStatus.Invalid; } } }
                        else if(value is not null) return HttpValueParseStatus.Invalid;
                        if(name is CacheDirectives.Public or CacheDirectives.Private) foreach(var previous in directives.AsSpan()) if(previous.Name is CacheDirectives.Public or CacheDirectives.Private) return HttpValueParseStatus.Invalid;
                    }
                    directives.Add(new(name, value));
                }
            }
            result = new(directives.AsSpan().ToArray()); return HttpValueParseStatus.Success;
        } catch(OverflowException) { return HttpValueParseStatus.LimitExceeded; }
        finally { directives.Dispose(); }
    }
    private static bool IsDuration(string name) => name is CacheDirectives.MaxAge or CacheDirectives.SharedMaxAge or CacheDirectives.StaleWhileRevalidate or CacheDirectives.StaleIfError;
    private static bool IsKnown(string name) => IsDuration(name) || name is CacheDirectives.Public or CacheDirectives.Private or CacheDirectives.NoCache or CacheDirectives.NoStore or CacheDirectives.MustRevalidate or CacheDirectives.Immutable;
}
