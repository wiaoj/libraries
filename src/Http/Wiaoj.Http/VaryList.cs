using System.Buffers;
using Wiaoj.Http.Internal;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

/// <summary>Immutable, ordered, case-insensitive HTTP Vary fields.</summary>
public sealed class VaryList : IReadOnlyCollection<string> {
    private static readonly SearchValues<char> TokenChars = SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");
    private readonly string[] _fields;
    private readonly string _formatted;
    private VaryList(string[] fields) { _fields = fields; _formatted = string.Join(HttpSyntax.ListDelimiter, fields); }
    public static VaryList Empty { get; } = new([]);
    public static VaryList Any { get; } = new([HttpSyntax.Wildcard]);
    public bool IsAny => _fields.Length == 1 && _fields[0] == HttpSyntax.Wildcard;
    public int Count => _fields.Length;
    /// <summary>Views immutable field names without allocating an enumerator or copying the list.</summary>
    public ReadOnlySpan<string> AsSpan() => _fields;
    public static VaryList Of(params ReadOnlySpan<string> fields) => Merge(null, fields);
    public static VaryList Parse(string? value, HttpInputLimits? limits = null) => Read(value, limits).GetValueOrThrow();
    public static bool TryParse(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out VaryList? value, HttpInputLimits? limits = null) => Read(text, limits).TryGetValue(out value);
    public static HttpReadResult<VaryList> Read(string? text, HttpInputLimits? limits = null) =>
        ResponseHeaderReader.ReadVary(text is null ? null : new[] { text }, limits ?? HttpInputLimits.Unlimited);

    /// <summary>Combines an existing header and added fields in one pass, using pooled overflow storage.</summary>
    public static VaryList Merge(string? existing, params ReadOnlySpan<string> fields) {
        InlineBuffer<string> storage = default;
        var values = new ValueList<string>(storage);
        bool any = false;
        try {
            ReadOnlySpan<char> existingSpan = existing.AsSpan();
            foreach(var entry in existingSpan.Split(HttpSyntax.ListSeparator)) {
                var field = existingSpan[entry].Trim();
                if(field.IsEmpty) continue;
                Validate(field);
                if(field.SequenceEqual(HttpSyntax.Wildcard)) any = true;
                else if(!any && !Contains(values.AsSpan(), field)) values.Add(field.ToString());
            }
            foreach(string fieldText in fields) {
                var field = fieldText.AsSpan().Trim();
                Validate(field);
                if(field.SequenceEqual(HttpSyntax.Wildcard)) any = true;
                else if(!any && !Contains(values.AsSpan(), field)) {
                    values.Add(field.Length == fieldText.Length ? fieldText : field.ToString());
                }
            }
            if(any) return Any;
            return values.Count == 0 ? Empty : new(values.AsSpan().ToArray());
        } finally { values.Dispose(); }
    }
    public VaryList With(string field) {
        var trimmed = field.AsSpan().Trim();
        Validate(trimmed);
        if(trimmed.SequenceEqual(HttpSyntax.Wildcard)) return Any;
        if(IsAny || Contains(_fields, trimmed)) return this;
        var fields = new string[_fields.Length + 1];
        _fields.CopyTo(fields, 0);
        fields[^1] = trimmed.Length == field.Length ? field : trimmed.ToString();
        return new(fields);
    }
    private static bool Contains(ReadOnlySpan<string> values, ReadOnlySpan<char> value) {
        foreach(string existing in values) if(value.Equals(existing, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
    public static bool IsValidFieldName(ReadOnlySpan<char> field) => !field.IsEmpty && !field.ContainsAnyExcept(TokenChars);
    private static void Validate(ReadOnlySpan<char> field) {
        if(!IsValidFieldName(field)) throw new ArgumentException("Invalid HTTP field name.", nameof(field));
    }
    /// <summary>Tests membership without parsing or allocating a field list.</summary>
    public static bool HeaderContains(ReadOnlySpan<char> header, ReadOnlySpan<char> field) {
        if(header.IsEmpty) return false;
        foreach(var entry in header.Split(HttpSyntax.ListSeparator)) {
            var token = header[entry].Trim();
            if(token.SequenceEqual(HttpSyntax.Wildcard) || token.Equals(field, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
    public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)_fields).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => _fields.GetEnumerator();
    public override string ToString() => _formatted;
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
}
