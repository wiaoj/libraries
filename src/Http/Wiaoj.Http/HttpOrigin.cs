using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>A serialized HTTP(S) origin or the explicit opaque origin token <c>null</c>.</summary>
public readonly struct HttpOrigin {
    private readonly Uri? _uri;

    private HttpOrigin(Uri? uri, bool isOpaque) {
        _uri = uri;
        IsOpaque = isOpaque;
    }

    public bool IsOpaque { get; }
    public string? Scheme => _uri?.Scheme;
    public string? Host => _uri?.IdnHost;
    public int? EffectivePort => _uri?.Port;

    /// <summary>Compares scheme, host and effective port. Opaque and uninitialized origins never match.</summary>
    public bool IsSameOrigin(HttpOrigin other) =>
        _uri is not null && other._uri is not null &&
        _uri.Port == other._uri.Port &&
        StringComparer.OrdinalIgnoreCase.Equals(_uri.Scheme, other._uri.Scheme) &&
        StringComparer.OrdinalIgnoreCase.Equals(_uri.IdnHost, other._uri.IdnHost);

    /// <summary>Reads one raw Origin field line; null input denotes an absent field.</summary>
    /// <remarks>Lists, non-HTTP(S) schemes, and non-ASCII host spellings are not supported. Use the ASCII IDNA form.</remarks>
    public static HttpResult<HttpOrigin> Read(IEnumerable<string?>? lines, HttpInputLimits? limits = null) {
        if(lines is null)
            return new HttpAbsent();

        limits ??= HttpInputLimits.Unlimited;
        using var enumerator = lines.GetEnumerator();
        if(!enumerator.MoveNext())
            return new HttpInvalid();

        string? raw = enumerator.Current;
        long characters = raw?.Length ?? 0;
        if(!limits.Allows(characters, 1))
            return new HttpLimitExceeded();
        if(enumerator.MoveNext())
            return limits.Allows(characters + (enumerator.Current?.Length ?? 0), 2)
                ? new HttpInvalid()
                : new HttpLimitExceeded();

        ReadOnlySpan<char> value = raw.AsSpan().Trim(HttpSyntax.OptionalWhitespace);
        if(value.SequenceEqual("null"))
            return new HttpSuccess<HttpOrigin>(new HttpOrigin(null, true));

        int colon = value.IndexOf("://", StringComparison.Ordinal);
        if(colon <= 0 || colon + 3 >= value.Length || !IsScheme(value[..colon]))
            return new HttpInvalid();
        ReadOnlySpan<char> authority = value[(colon + 3)..];
        foreach(char c in authority) {
            if(!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or ':' or '[' or ']'))
                return new HttpInvalid();
        }

        if(authority[^1] == ':' || !Uri.TryCreate(value.ToString(), UriKind.Absolute, out Uri? uri)
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.UserInfo.Length != 0)
            return new HttpInvalid();

        if(uri.Scheme is not ("http" or "https"))
            return new HttpUnsupported();

        if(uri.HostNameType == UriHostNameType.IPv4) {
            int port = authority.IndexOf(':');
            ReadOnlySpan<char> rawHost = port < 0 ? authority : authority[..port];
            if(!rawHost.SequenceEqual(uri.Host))
                return new HttpInvalid();
        }

        return new HttpSuccess<HttpOrigin>(new HttpOrigin(uri, false));
    }

    private static bool IsScheme(ReadOnlySpan<char> value) {
        if(value.IsEmpty || !char.IsAsciiLetter(value[0]))
            return false;

        foreach(char c in value[1..]) {
            if(!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '-' or '.'))
                return false;
        }

        return true;
    }
}
