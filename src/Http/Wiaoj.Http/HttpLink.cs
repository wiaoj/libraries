using System.Collections;
using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>A Link parameter with a decoded printable ASCII value; null means a valueless extension.</summary>
public readonly struct LinkParameter {
    private readonly string? _name;
    public string Name => _name ?? string.Empty;
    public string? Value { get; }
    public bool IsEmpty => _name is null;
    public LinkParameter(string name, string? value) {
        ArgumentNullException.ThrowIfNull(name);
        if(!VaryList.IsValidFieldName(name)) throw new ArgumentException("Invalid Link parameter name.", nameof(name));
        if(name.EndsWith('*')) throw new NotSupportedException("Extended Link attributes require a separate RFC 8187 model.");
        if(value is not null) foreach(char c in value) if(c < ' ' || c > '~') throw new ArgumentException("Link parameter values must be printable ASCII.", nameof(value));
        _name = name; Value = value;
    }
    public static LinkParameter Relation(string relation) { ArgumentNullException.ThrowIfNull(relation); return new("rel", relation); }
    public static LinkParameter Anchor(string uriReference) => new("anchor", HttpUriReference.ParseEncoded(uriReference).ToString());
    public static LinkParameter Title(string title) { ArgumentNullException.ThrowIfNull(title); return new("title", title); }
    public static LinkParameter MediaType(string mediaType) {
        ArgumentNullException.ThrowIfNull(mediaType);
        if(!System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(mediaType, out _)) throw new ArgumentException("Invalid media type.", nameof(mediaType));
        return new("type", mediaType);
    }
    public static LinkParameter HrefLanguage(LanguageTag language) => language.IsEmpty ? throw new ArgumentException("A language is required.", nameof(language)) : new("hreflang", language.Value);
    internal int GetFormattedLength() {
        if(IsEmpty) throw new ArgumentException("A default Link parameter is invalid.");
        long length = 2L + Name.Length;
        if(Value is { } value) { length += 3L + value.Length; foreach(char c in value) if(c is '"' or '\\') length++; }
        return checked((int)length);
    }
    internal void Write(Span<char> output, ref int offset) {
        output[offset++] = ';'; output[offset++] = ' '; Name.AsSpan().CopyTo(output[offset..]); offset += Name.Length;
        if(Value is not { } value) return;
        output[offset++] = '='; output[offset++] = '"';
        foreach(char c in value) { if(c is '"' or '\\') output[offset++] = '\\'; output[offset++] = c; }
        output[offset++] = '"';
    }
}

/// <summary>A validated Link with explicit attributes, including an optional context-changing anchor.</summary>
public sealed class HttpLink : IReadOnlyList<LinkParameter> {
    private readonly LinkParameter[] _parameters;
    private readonly string _formatted;
    public string Target { get; }
    public string Relation => Find("rel")!;
    public string? Anchor => Find("anchor");
    public string? Title => Find("title");
    public string? MediaType => Find("type");
    private HttpLink(string target, LinkParameter[] parameters, int length) {
        Target = target; _parameters = parameters;
        _formatted = string.Create(length, this, static (output, link) => {
            int offset = 0; output[offset++] = '<'; link.Target.AsSpan().CopyTo(output[offset..]); offset += link.Target.Length; output[offset++] = '>';
            foreach(var parameter in link._parameters) parameter.Write(output, ref offset);
        });
    }
    public static HttpLink Create(string target, string relation) => Create(target, LinkParameter.Relation(relation));
    public static HttpLink Create(string target, params ReadOnlySpan<LinkParameter> parameters) => Create(target, HttpInputLimits.Unlimited, parameters);
    public static HttpLink Create(string target, HttpInputLimits limits, params ReadOnlySpan<LinkParameter> parameters) {
        ArgumentNullException.ThrowIfNull(target); ArgumentNullException.ThrowIfNull(limits);
        if(!limits.Allows(target.Length, parameters.Length)) throw new ArgumentException("Link exceeds configured limits.", nameof(parameters));
        try { _ = HttpUriReference.ParseEncoded(target, limits); }
        catch(FormatException error) { throw new ArgumentException("Invalid encoded Link target.", nameof(target), error); }
        long length = target.Length + 2L; int relations = 0;
        for(int i = 0; i < parameters.Length; i++) {
            var parameter = parameters[i]; length += parameter.GetFormattedLength();
            if(parameter.Name.Equals("rel", StringComparison.OrdinalIgnoreCase)) { relations++; if(!ValidRelations(parameter.Value)) throw new ArgumentException("Invalid Link relations.", nameof(parameters)); }
            if(parameter.Name.Equals("anchor", StringComparison.OrdinalIgnoreCase)) { if(parameter.Value is null) throw new ArgumentException("Anchor requires a value.", nameof(parameters)); _ = HttpUriReference.ParseEncoded(parameter.Value, limits); }
            if(IsSingleton(parameter.Name)) for(int j = 0; j < i; j++) if(parameters[j].Name.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Duplicate singleton Link parameter.", nameof(parameters));
        }
        if(relations != 1) throw new ArgumentException("Exactly one rel parameter is required.", nameof(parameters));
        if(length > int.MaxValue || !limits.Allows(length, parameters.Length)) throw new ArgumentException("Link exceeds configured limits.", nameof(parameters));
        return new(target, parameters.ToArray(), (int)length);
    }
    internal static bool IsSingleton(string name) => name.Equals("rel", StringComparison.OrdinalIgnoreCase) || name.Equals("anchor", StringComparison.OrdinalIgnoreCase) || name.Equals("title", StringComparison.OrdinalIgnoreCase) || name.Equals("type", StringComparison.OrdinalIgnoreCase) || name.Equals("media", StringComparison.OrdinalIgnoreCase);
    private static bool ValidRelations(string? value) {
        if(string.IsNullOrEmpty(value) || value[0] == ' ' || value[^1] == ' ') return false;
        foreach(var range in value.AsSpan().Split(' ')) {
            var relation = value.AsSpan()[range]; if(relation.IsEmpty) continue;
            if(relation.Contains(':')) { if(!Uri.TryCreate(relation.ToString(), UriKind.Absolute, out _)) return false; }
            else { if(!char.IsAsciiLetter(relation[0])) return false; foreach(char c in relation) if(!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')) return false; }
        }
        return true;
    }
    private string? Find(string name) { foreach(var parameter in _parameters) if(parameter.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return parameter.Value; return null; }
    public bool ContainsRelation(ReadOnlySpan<char> relation) {
        if(relation.IsEmpty) return false;
        foreach(var range in Relation.AsSpan().Split(' ')) if(Relation.AsSpan()[range].Equals(relation, relation.Contains(':') ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    /// <summary>Resolves target and anchor separately against the representation URI. Never silently ignores anchor.</summary>
    public ResolvedHttpLink Resolve(Uri representationUri) {
        ArgumentNullException.ThrowIfNull(representationUri);
        if(!representationUri.IsAbsoluteUri) throw new ArgumentException("An absolute representation URI is required.", nameof(representationUri));
        return new(new Uri(representationUri, Target), Anchor is { } anchor ? new Uri(representationUri, anchor) : representationUri);
    }
    public int Count => _parameters.Length;
    public LinkParameter this[int index] => _parameters[index];
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<LinkParameter> GetEnumerator() => ((IEnumerable<LinkParameter>)_parameters).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
public readonly record struct ResolvedHttpLink(Uri Target, Uri Context);
