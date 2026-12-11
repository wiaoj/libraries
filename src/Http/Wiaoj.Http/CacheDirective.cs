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
        if(normalizedName is CacheDirectives.MaxAge or CacheDirectives.SharedMaxAge) {
            if(!IsDeltaSeconds(value)) throw new ArgumentException("Cache duration must contain only ASCII digits.", nameof(value));
        } else if(value is not null) {
            foreach(char c in value) if(c < ' ' || c > '~') throw new ArgumentException("Directive values must be printable ASCII.", nameof(value));
        }
        _name = normalizedName; Value = value;
    }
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
            if(!CacheDirectives.UsesDeltaSecondsToken(Name)) {
                length += 2; foreach(char c in value) if(c is '"' or '\\') length++;
            }
        }
        return checked((int)length);
    }
    internal void Write(Span<char> output, ref int offset) {
        Name.AsSpan().CopyTo(output[offset..]); offset += Name.Length;
        if(Value is not { } value) return;
        output[offset++] = '=';
        if(CacheDirectives.UsesDeltaSecondsToken(Name)) {
            value.AsSpan().CopyTo(output[offset..]); offset += value.Length;
            return;
        }
        output[offset++] = '"';
        foreach(char c in value) { if(c is '"' or '\\') output[offset++] = '\\'; output[offset++] = c; }
        output[offset++] = '"';
    }
}
