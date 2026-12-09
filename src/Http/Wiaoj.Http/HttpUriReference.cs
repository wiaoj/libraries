using System.Buffers;
using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>Immutable encoded URI reference. Parsing preserves original wire spelling; query edits normalize query components.</summary>
public sealed class HttpUriReference {
    private static readonly SearchValues<char> Allowed = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~:/?#[]@!$&'()*+,;=%");
    private readonly string _prefix, _queryText;
    private readonly string? _fragment;
    private readonly string _formatted;
    private readonly HttpInputLimits _limits;
    public HttpQuery Query { get; }
    public bool HasQuery { get; }
    public bool HasFragment => _fragment is not null;
    public string ReferenceWithoutQueryOrFragment => _prefix;
    public string? EncodedFragment => _fragment;
    private HttpUriReference(string prefix, HttpQuery query, string queryText, bool hasQuery, string? fragment, HttpInputLimits limits)
        : this(prefix, query, queryText, hasQuery, fragment, limits, string.Empty) {
        int length = checked(prefix.Length + (hasQuery ? queryText.Length + 1 : 0) + (fragment is null ? 0 : fragment.Length + 1));
        _formatted = string.Create(length, this, static (output, value) => {
            int offset = 0;
            value._prefix.AsSpan().CopyTo(output); offset += value._prefix.Length;
            if(value.HasQuery) { output[offset++] = '?'; value._queryText.AsSpan().CopyTo(output[offset..]); offset += value._queryText.Length; }
            if(value._fragment is { } fragment) { output[offset++] = '#'; fragment.AsSpan().CopyTo(output[offset..]); }
        });
    }
    private HttpUriReference(string prefix, HttpQuery query, string queryText, bool hasQuery, string? fragment, HttpInputLimits limits, string formatted) {
        long length = prefix.Length + (hasQuery ? queryText.Length + 1L : 0L) + (fragment is null ? 0L : fragment.Length + 1L);
        if(length > int.MaxValue || !limits.Allows(length, query.Count)) throw new ArgumentException("URI output exceeds configured limits.", nameof(limits));
        _prefix = prefix; Query = query; _queryText = queryText; HasQuery = hasQuery; _fragment = fragment; _limits = limits;
        _formatted = formatted;
    }
    public static bool TryParseEncoded(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out HttpUriReference? value, HttpInputLimits? limits = null) => ReadEncoded(text, limits).TryGetValue(out value);
    public static HttpReadResult<HttpUriReference> ReadEncoded(string? reference, HttpInputLimits? limits = null) {
        if(reference is null) return default;
        limits ??= HttpInputLimits.Unlimited;
        if(!limits.Allows(reference.Length, 0)) return HttpReadResult<HttpUriReference>.Failure(HttpReadStatus.LimitExceeded);
        try { return HttpReadResult<HttpUriReference>.Success(ParseEncoded(reference, limits)); }
        catch(FormatException) { return HttpReadResult<HttpUriReference>.Failure(HttpReadStatus.Invalid); }
        catch(ArgumentException) { return HttpReadResult<HttpUriReference>.Failure(HttpReadStatus.LimitExceeded); }
        catch(OverflowException) { return HttpReadResult<HttpUriReference>.Failure(HttpReadStatus.LimitExceeded); }
    }
    public static HttpUriReference ParseEncoded(string reference) => ParseEncoded(reference, HttpInputLimits.Unlimited);
    public static HttpUriReference ParseEncoded(string reference, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(reference); ArgumentNullException.ThrowIfNull(limits);
        if(!limits.Allows(reference.Length, 0)) throw new ArgumentException("URI input exceeds configured limits.", nameof(reference));
        if(reference.AsSpan().ContainsAnyExcept(Allowed) || !HasValidEscapes(reference) || !Uri.TryCreate(reference, UriKind.RelativeOrAbsolute, out _)) throw new FormatException("Invalid encoded URI reference.");
        int hash = reference.IndexOf('#');
        if(hash >= 0 && reference.AsSpan(hash + 1).Contains('#')) throw new FormatException("Escape fragment data containing '#'.");
        string? fragment = hash < 0 ? null : reference[(hash + 1)..];
        var beforeFragment = hash < 0 ? reference : reference[..hash];
        int question = beforeFragment.IndexOf('?');
        string prefix = question < 0 ? beforeFragment : beforeFragment[..question];
        string queryText = question < 0 ? string.Empty : beforeFragment[(question + 1)..];
        var query = HttpQuery.ParseEncoded(queryText, limits);
        return new(prefix, query, queryText, question >= 0, fragment, limits, reference);
    }
    public static HttpUriReference FromPath(string rawPath) => FromPath(rawPath, HttpInputLimits.Unlimited);
    /// <summary>Encodes a raw complete path; slash boundaries and dot segments are retained, not resolved.</summary>
    public static HttpUriReference FromPath(string rawPath, HttpInputLimits limits) {
        ArgumentNullException.ThrowIfNull(rawPath); ArgumentNullException.ThrowIfNull(limits);
        if(!limits.Allows(rawPath.Length, 0)) throw new ArgumentException("URI input exceeds configured limits.", nameof(rawPath));
        long length = 0; int pieces = 0;
        foreach(var range in rawPath.AsSpan().Split('/')) { length += UriComponentEncoding.GetLength(rawPath.AsSpan()[range]); pieces++; }
        length += pieces - 1L;
        if(length > int.MaxValue || !limits.Allows(length, 0)) throw new ArgumentException("URI output exceeds configured limits.", nameof(rawPath));
        string path = string.Create((int)length, rawPath, static (output, value) => {
            int offset = 0, index = 0;
            foreach(var range in value.AsSpan().Split('/')) {
                if(index++ > 0) output[offset++] = '/';
                UriComponentEncoding.Write(value.AsSpan()[range], output, ref offset);
            }
        });
        // A path starting // would be interpreted as an authority. Require the encoded-reference API for authorities.
        if(path.StartsWith("//", StringComparison.Ordinal)) throw new ArgumentException("A raw path must not be a network-path reference.", nameof(rawPath));
        return new(path, HttpQuery.Empty, string.Empty, false, null, limits, path);
    }
    public static HttpUriReference FromPathSegments(params ReadOnlySpan<string> segments) => FromPathSegments(HttpInputLimits.Unlimited, segments);
    public static HttpUriReference FromPathSegments(HttpInputLimits limits, params ReadOnlySpan<string> segments) {
        ArgumentNullException.ThrowIfNull(limits);
        long length = Math.Max(0, segments.Length - 1L);
        foreach(string segment in segments) { ArgumentNullException.ThrowIfNull(segment); length += UriComponentEncoding.GetLength(segment); }
        if(length > int.MaxValue || !limits.Allows(length, 0)) throw new ArgumentException("URI output exceeds configured limits.", nameof(segments));
        string path = string.Create((int)length, new SegmentState(segments), static (output, state) => {
            int offset = 0;
            for(int i = 0; i < state.Segments.Length; i++) {
                if(i > 0) output[offset++] = '/';
                UriComponentEncoding.Write(state.Segments[i], output, ref offset);
            }
        });
        if(path.StartsWith("//", StringComparison.Ordinal)) throw new ArgumentException("Empty leading segments must not create an authority.", nameof(segments));
        return new(path, HttpQuery.Empty, string.Empty, false, null, limits, path);
    }
    private readonly ref struct SegmentState(ReadOnlySpan<string> segments) { internal ReadOnlySpan<string> Segments { get; } = segments; }
    public HttpUriReference WithQuery(HttpQuery query) {
        ArgumentNullException.ThrowIfNull(query);
        return new(_prefix, query, query.ToString(), true, _fragment, _limits);
    }
    public HttpUriReference WithoutQuery() => new(_prefix, HttpQuery.Empty, string.Empty, false, _fragment, _limits);
    public HttpUriReference AppendQuery(string name, string? value) => WithQuery(Query.Append(name, value));
    public HttpUriReference SetQueryParameter(string name, string? value) => WithQuery(Query.Set(name, value));
    public HttpUriReference WithoutQueryParameter(string name) => HasQuery ? WithQuery(Query.Remove(name)) : this;
    /// <summary>Formats replacements directly into the final URI string without materializing edited query/reference objects.</summary>
    public string FormatWithQueryParameters(params ReadOnlySpan<QueryParameter> replacements) {
        if(replacements.IsEmpty) return _formatted;
        var plan = Query.PrepareReplacements(replacements); int length = ReplacementLength(plan);
        return string.Create(length, new ReplacementState(this, plan), static (output, state) => state.Owner.WriteReplacements(output, state.Plan));
    }
    public bool TryFormatWithQueryParameters(Span<char> destination, out int charsWritten, params ReadOnlySpan<QueryParameter> replacements) {
        charsWritten = 0;
        if(replacements.IsEmpty) return HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
        var plan = Query.PrepareReplacements(replacements); int length = ReplacementLength(plan);
        if(destination.Length < length) return false;
        WriteReplacements(destination, plan); charsWritten = length; return true;
    }
    private readonly ref struct ReplacementState(HttpUriReference owner, HttpQuery.ReplacementPlan plan) {
        internal HttpUriReference Owner { get; } = owner;
        internal HttpQuery.ReplacementPlan Plan { get; } = plan;
    }
    private int ReplacementLength(HttpQuery.ReplacementPlan plan) {
        long length = _prefix.Length + 1L + plan.FormattedLength + (_fragment is null ? 0L : _fragment.Length + 1L);
        if(length > int.MaxValue || !_limits.Allows(length, plan.Count)) throw new ArgumentException("URI output exceeds configured limits.", nameof(plan));
        return (int)length;
    }
    private void WriteReplacements(Span<char> output, HttpQuery.ReplacementPlan plan) {
        _prefix.AsSpan().CopyTo(output); int offset = _prefix.Length; output[offset++] = '?'; plan.Write(output, ref offset);
        if(_fragment is { } fragment) { output[offset++] = '#'; fragment.AsSpan().CopyTo(output[offset..]); }
    }
    public HttpUriReference WithFragment(string rawFragment) {
        ArgumentNullException.ThrowIfNull(rawFragment);
        int length = UriComponentEncoding.GetLength(rawFragment);
        long total = _prefix.Length + (HasQuery ? _queryText.Length + 1L : 0L) + length + 1L;
        if(!_limits.Allows(total, Query.Count)) throw new ArgumentException("URI output exceeds configured limits.", nameof(rawFragment));
        string fragment = string.Create(length, rawFragment, static (output, value) => { int offset = 0; UriComponentEncoding.Write(value, output, ref offset); });
        return new(_prefix, Query, _queryText, HasQuery, fragment, _limits);
    }
    public HttpUriReference WithoutFragment() => new(_prefix, Query, _queryText, HasQuery, null, _limits);
    /// <summary>Explicit RFC resolution using System.Uri, separate from raw path composition. Application scheme/host policy is caller-owned.</summary>
    public HttpUriReference ResolveAgainst(Uri baseUri) {
        ArgumentNullException.ThrowIfNull(baseUri);
        if(!baseUri.IsAbsoluteUri) throw new ArgumentException("An absolute base is required.", nameof(baseUri));
        return ParseEncoded(new Uri(baseUri, _formatted).AbsoluteUri, _limits);
    }
    private static bool HasValidEscapes(ReadOnlySpan<char> value) {
        for(int i = 0; i < value.Length; i++) if(value[i] == '%') {
            if(i + 2 >= value.Length || !char.IsAsciiHexDigit(value[i + 1]) || !char.IsAsciiHexDigit(value[i + 2])) return false;
            i += 2;
        }
        return true;
    }
    public int GetFormattedLength() => _formatted.Length;
    public bool TryFormat(Span<char> destination, out int charsWritten) => HeaderFormatting.TryCopy(_formatted, destination, out charsWritten);
    public override string ToString() => _formatted;
}
