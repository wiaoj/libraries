using System.Collections;
using Wiaoj.Http.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Primitives.Buffers;

namespace Wiaoj.Http;

public enum QueryKeyComparison { Ordinal, OrdinalIgnoreCase }

/// <summary>Decoded query data. Null Value means key-only; empty string means name=.</summary>
public readonly struct QueryParameter {
    private readonly string? _name;
    public string Name => _name ?? string.Empty;
    public string? Value { get; }
    public bool IsEmpty => _name is null;
    internal int EncodedLength { get; }
    public QueryParameter(string name) : this(name, null) { }
    public QueryParameter(string name, string? value) {
        Preca.ThrowIfNull(name, static () => new ArgumentNullException(nameof(name)));
        EncodedLength = checked(UriComponentEncoding.GetLength(name) + (value is null ? 0 : 1 + UriComponentEncoding.GetLength(value)));
        _name = name; Value = value;
    }
}

/// <summary>Immutable ordered query pairs. Output excludes '?'; encoding follows RFC 3986, not form encoding.</summary>
public sealed class HttpQuery : IReadOnlyList<QueryParameter> {
    private readonly QueryParameter[] _parameters;
    private readonly string _formatted;
    private readonly HttpInputLimits _limits;
    public QueryKeyComparison Comparison { get; }
    private HttpQuery(QueryParameter[] parameters, string formatted, HttpInputLimits limits, QueryKeyComparison comparison) {
        _parameters = parameters; _formatted = formatted; _limits = limits; Comparison = comparison;
    }
    public static HttpQuery Empty { get; } = new([], string.Empty, HttpInputLimits.Unlimited, QueryKeyComparison.Ordinal);
    public static HttpQuery Create(params ReadOnlySpan<QueryParameter> parameters) => Create(HttpInputLimits.Unlimited, QueryKeyComparison.Ordinal, parameters);
    public static HttpQuery Create(HttpInputLimits limits, params ReadOnlySpan<QueryParameter> parameters) => Create(limits, QueryKeyComparison.Ordinal, parameters);
    public static HttpQuery Create(QueryKeyComparison comparison, params ReadOnlySpan<QueryParameter> parameters) => Create(HttpInputLimits.Unlimited, comparison, parameters);
    public static HttpQuery Create(HttpInputLimits limits, QueryKeyComparison comparison, params ReadOnlySpan<QueryParameter> parameters) {
        Preca.ThrowIfNull(limits, static () => new ArgumentNullException(nameof(limits))); ValidateComparison(comparison);
        if(parameters.IsEmpty && ReferenceEquals(limits, HttpInputLimits.Unlimited) && comparison == QueryKeyComparison.Ordinal) return Empty;
        long length = Math.Max(0, parameters.Length - 1L);
        foreach(var parameter in parameters) {
            if(parameter.IsEmpty) throw new ArgumentException("A default query parameter is invalid.", nameof(parameters));
            length += parameter.EncodedLength;
        }
        if(length > int.MaxValue || !limits.Allows(length, parameters.Length)) throw new ArgumentException("Query output exceeds configured limits.", nameof(parameters));
        var copy = parameters.ToArray();
        string formatted = string.Create((int)length, copy, static (output, values) => {
            int offset = 0;
            for(int i = 0; i < values.Length; i++) {
                if(i > 0) output[offset++] = '&';
                UriComponentEncoding.Write(values[i].Name, output, ref offset);
                if(values[i].Value is { } value) { output[offset++] = '='; UriComponentEncoding.Write(value, output, ref offset); }
            }
        });
        return new(copy, formatted, limits, comparison);
    }
    public HttpQuery WithComparison(QueryKeyComparison comparison) {
        ValidateComparison(comparison);
        return comparison == Comparison ? this : new(_parameters, _formatted, _limits, comparison);
    }
    public HttpQuery Append(string name) => Append(new QueryParameter(name));
    public HttpQuery Append(string name, string? value) => Append(new QueryParameter(name, value));
    public HttpQuery Append(params ReadOnlySpan<QueryParameter> parameters) {
        if(parameters.IsEmpty) return this;
        long length = _formatted.Length + (Count == 0 ? 0L : 1L) + parameters.Length - 1L;
        foreach(var parameter in parameters) {
            if(parameter.IsEmpty) throw new ArgumentException("A default query parameter is invalid.", nameof(parameters));
            length += parameter.EncodedLength;
        }
        if(length > int.MaxValue || !_limits.Allows(length, Count + (long)parameters.Length)) throw new ArgumentException("Query output exceeds configured limits.", nameof(parameters));
        InlineBuffer<QueryParameter> storage = default;
        var values = new ValueList<QueryParameter>(storage);
        try {
            foreach(var parameter in _parameters) values.Add(parameter);
            foreach(var parameter in parameters) values.Add(parameter);
            return Create(_limits, Comparison, values.AsSpan());
        } finally { values.Dispose(); }
    }
    /// <summary>Replaces all matching keys at the first match's position; appends if absent.</summary>
    public HttpQuery Set(string name, string? value) => SetValues(name, value);
    /// <summary>Replaces matching keys in place with the supplied ordered values. Zero values removes the key.</summary>
    public HttpQuery SetValues(string name, params ReadOnlySpan<string?> values) {
        _ = new QueryParameter(name);
        long length = 0, count = values.Length;
        foreach(var parameter in _parameters) if(!KeyEquals(parameter.Name, name)) { length += parameter.EncodedLength; count++; }
        foreach(string? value in values) length += new QueryParameter(name, value).EncodedLength;
        length += Math.Max(0, count - 1);
        if(length > int.MaxValue || !_limits.Allows(length, count)) throw new ArgumentException("Query output exceeds configured limits.", nameof(values));
        InlineBuffer<QueryParameter> storage = default;
        var result = new ValueList<QueryParameter>(storage);
        bool inserted = false;
        try {
            foreach(var parameter in _parameters) {
                if(KeyEquals(parameter.Name, name)) {
                    if(!inserted) { foreach(string? value in values) result.Add(new(name, value)); inserted = true; }
                } else result.Add(parameter);
            }
            if(!inserted) foreach(string? value in values) result.Add(new(name, value));
            return Create(_limits, Comparison, result.AsSpan());
        } finally { result.Dispose(); }
    }
    public HttpQuery Remove(string name) => SetValues(name, []);
    internal ReplacementPlan PrepareReplacements(ReadOnlySpan<QueryParameter> replacements) => new(this, replacements);
    internal readonly ref struct ReplacementPlan {
        private const int LinearLookupThreshold = 8;
        private readonly HttpQuery _query;
        private readonly ReadOnlySpan<QueryParameter> _replacements;
        private readonly Dictionary<string, int>? _lookup;
        internal int FormattedLength { get; }
        internal int Count { get; }
        internal ReplacementPlan(HttpQuery query, ReadOnlySpan<QueryParameter> replacements) {
            _query = query; _replacements = replacements;
            if(replacements.Length > query._limits.MaxItems) throw new ArgumentException("Query output exceeds configured limits.", nameof(replacements));
            _lookup = replacements.Length > LinearLookupThreshold ? new(replacements.Length, query.Comparison == QueryKeyComparison.Ordinal ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase) : null;
            long length = 0, count = replacements.Length;
            for(int i = 0; i < replacements.Length; i++) {
                if(replacements[i].IsEmpty) throw new ArgumentException("A default replacement is invalid.", nameof(replacements));
                length += replacements[i].EncodedLength;
                if(_lookup is { } lookup) { if(!lookup.TryAdd(replacements[i].Name, i)) throw new ArgumentException("Replacement names must be unique under query comparison.", nameof(replacements)); }
                else for(int j = 0; j < i; j++) if(query.KeyEquals(replacements[i].Name, replacements[j].Name)) throw new ArgumentException("Replacement names must be unique under query comparison.", nameof(replacements));
            }
            foreach(var parameter in query._parameters) if(IndexOf(parameter.Name) < 0) { length += parameter.EncodedLength; count++; }
            length += Math.Max(0, count - 1);
            if(length > int.MaxValue || !query._limits.Allows(length, count)) throw new ArgumentException("Query output exceeds configured limits.", nameof(replacements));
            FormattedLength = (int)length; Count = (int)count;
        }
        private int IndexOf(string name) {
            if(_lookup is { } lookup) return lookup.TryGetValue(name, out int index) ? index : -1;
            for(int i = 0; i < _replacements.Length; i++) if(_query.KeyEquals(_replacements[i].Name, name)) return i;
            return -1;
        }
        internal void Write(Span<char> output, ref int offset) {
            using var seen = new ValueBuffer<bool>(_replacements.Length, stackalloc bool[16]); seen.Span.Clear();
            int written = 0;
            foreach(var parameter in _query._parameters) {
                int index = IndexOf(parameter.Name);
                if(index < 0) WritePair(parameter, output, ref offset, ref written);
                else if(!seen.Span[index]) { WritePair(_replacements[index], output, ref offset, ref written); seen.Span[index] = true; }
            }
            for(int i = 0; i < _replacements.Length; i++) if(!seen.Span[i]) WritePair(_replacements[i], output, ref offset, ref written);
        }
        private static void WritePair(QueryParameter parameter, Span<char> output, ref int offset, ref int count) {
            if(count++ > 0) output[offset++] = '&';
            UriComponentEncoding.Write(parameter.Name, output, ref offset);
            if(parameter.Value is { } value) { output[offset++] = '='; UriComponentEncoding.Write(value, output, ref offset); }
        }
    }
    public static HttpQuery FromPairs(IEnumerable<KeyValuePair<string, string?>> pairs) => FromPairs(pairs, HttpInputLimits.Unlimited, QueryKeyComparison.Ordinal);
    public static HttpQuery FromPairs(IEnumerable<KeyValuePair<string, string?>> pairs, HttpInputLimits limits, QueryKeyComparison comparison) =>
        ReadPairs(pairs, limits, comparison).GetValueOrThrow();

    /// <summary>Reads already decoded pairs without form decoding. Malformed UTF-16 is invalid; output limits survive edits.</summary>
    public static HttpReadResult<HttpQuery> ReadPairs(IEnumerable<KeyValuePair<string, string?>> pairs, HttpInputLimits? limits = null,
        QueryKeyComparison comparison = QueryKeyComparison.Ordinal) {
        limits ??= HttpInputLimits.Unlimited;
        Preca.ThrowIfNull(pairs, static () => new ArgumentNullException(nameof(pairs))); Preca.ThrowIfNull(limits, static () => new ArgumentNullException(nameof(limits))); ValidateComparison(comparison);
        InlineBuffer<QueryParameter> storage = default;
        var values = new ValueList<QueryParameter>(storage);
        long length = 0;
        try {
            foreach(var pair in pairs) {
                QueryParameter parameter;
                // Catch only component validation, never exceptions thrown by the caller's enumerable.
                try { parameter = new QueryParameter(pair.Key, pair.Value); }
                catch(ArgumentException) { return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.Invalid); }
                catch(OverflowException) { return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded); }
                length += (values.Count > 0 ? 1L : 0L) + parameter.EncodedLength;
                if(length > int.MaxValue || !limits.Allows(length, values.Count + 1L)) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded);
                values.Add(parameter);
            }
            return HttpReadResult<HttpQuery>.Success(Create(limits, comparison, values.AsSpan()));
        } finally { values.Dispose(); }
    }
    private bool KeyEquals(string a, string b) => string.Equals(a, b, Comparison == QueryKeyComparison.Ordinal ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    private static void ValidateComparison(QueryKeyComparison comparison) {
        if(!Enum.IsDefined(comparison)) throw new ArgumentOutOfRangeException(nameof(comparison));
    }
    public static HttpQuery ParseEncoded(ReadOnlySpan<char> query, HttpInputLimits? limits = null,
        QueryKeyComparison comparison = QueryKeyComparison.Ordinal) => ReadEncoded(query, limits, comparison).GetValueOrThrow();

    public static bool TryParseEncoded(ReadOnlySpan<char> query, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out HttpQuery? value,
        HttpInputLimits? limits = null, QueryKeyComparison comparison = QueryKeyComparison.Ordinal) =>
        ReadEncoded(query, limits, comparison).TryGetValue(out value);

    /// <summary>Reads an RFC 3986 component without '?'. A literal '+' remains a plus.</summary>
    public static HttpReadResult<HttpQuery> ReadEncoded(ReadOnlySpan<char> query, HttpInputLimits? limits = null,
        QueryKeyComparison comparison = QueryKeyComparison.Ordinal) {
        limits ??= HttpInputLimits.Unlimited;
        ValidateComparison(comparison);
        if(!limits.Allows(query.Length, 0)) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded);
        if(query.IsEmpty) return HttpReadResult<HttpQuery>.Success(Create(limits, comparison, []));
        int count = 1;
        foreach(char c in query) if(c == '&') { if(++count > limits.MaxItems) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded); }
        if(count > limits.MaxItems) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded);
        InlineBuffer<QueryParameter> storage = default;
        var values = new ValueList<QueryParameter>(storage);
        long length = count - 1L;
        try {
            foreach(var range in query.Split('&')) {
                var entry = query[range]; int equals = entry.IndexOf('=');
                if(!UriComponentEncoding.TryDecode(equals < 0 ? entry : entry[..equals], out string name)) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.Invalid);
                string? value = null;
                if(equals >= 0) { if(!UriComponentEncoding.TryDecode(entry[(equals + 1)..], out string decoded)) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.Invalid); value = decoded; }
                var parameter = new QueryParameter(name, value); length += parameter.EncodedLength;
                if(!limits.Allows(length, count)) return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded);
                values.Add(parameter);
            }
            return HttpReadResult<HttpQuery>.Success(Create(limits, comparison, values.AsSpan()));
        } catch(OverflowException) { return HttpReadResult<HttpQuery>.Failure(HttpReadStatus.LimitExceeded); }
        finally { values.Dispose(); }
    }
    public string ToCanonicalString(QueryCanonicalOptions? options = null, HttpInputLimits? limits = null) =>
        QueryCanonical.Build(CanonicalPairs(), options ?? QueryCanonicalOptions.Default, limits ?? _limits);

    public HttpReadResult<string> ReadCanonicalString(QueryCanonicalOptions? options = null, HttpInputLimits? limits = null) {
        var status = QueryCanonical.TryBuild(CanonicalPairs(), out var value, options ?? QueryCanonicalOptions.Default, limits ?? _limits);
        return new(status, value);
    }

    private IEnumerable<KeyValuePair<string, string?>> CanonicalPairs() {
        foreach(var pair in _parameters) yield return new(pair.Name, pair.Value);
    }

    public int Count => _parameters.Length;
    public QueryParameter this[int index] => _parameters[index];
    public ReadOnlySpan<QueryParameter> AsSpan() => _parameters;
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
    public IEnumerator<QueryParameter> GetEnumerator() => ((IEnumerable<QueryParameter>)_parameters).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
