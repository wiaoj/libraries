using Wiaoj.Http.Internal;

namespace Wiaoj.Http;

/// <summary>The relationship between the request's initiator and target.</summary>
public enum FetchSite {
    None,
    SameOrigin,
    SameSite,
    CrossSite
}

/// <summary>The request mode defined by Fetch.</summary>
public enum FetchMode {
    SameOrigin,
    Cors,
    NoCors,
    Navigate,
    WebSocket,
    WebTransport
}

/// <summary>The request destination defined by Fetch.</summary>
public enum FetchDestination {
    Empty,
    Audio,
    AudioWorklet,
    Document,
    Embed,
    Font,
    Frame,
    Iframe,
    Image,
    Json,
    Manifest,
    Object,
    PaintWorklet,
    Report,
    Script,
    ServiceWorker,
    SharedWorker,
    Style,
    Text,
    Track,
    Video,
    WebIdentity,
    Worker,
    Xslt
}

/// <summary>Reads Fetch Metadata request fields without interpreting authorization policy.</summary>
/// <remarks>
/// Pass null for an absent field. A non-null source must contain exactly one raw field line;
/// the readers do not accept comma-joined values or Structured Field parameters.
/// Omitted or null limits are unlimited. Missing fields return <see cref="HttpAbsent"/>;
/// a present ?0 user field returns a successful false value.
/// </remarks>
public static class FetchMetadataHeaderReader {
    public static HttpResult<FetchSite> ReadSite(IEnumerable<string?>? lines, HttpInputLimits? limits = null) =>
        Read<FetchSite>(lines, limits, ParseSite);

    public static HttpResult<FetchMode> ReadMode(IEnumerable<string?>? lines, HttpInputLimits? limits = null) =>
        Read<FetchMode>(lines, limits, ParseMode);

    public static HttpResult<FetchDestination> ReadDestination(IEnumerable<string?>? lines, HttpInputLimits? limits = null) =>
        Read<FetchDestination>(lines, limits, ParseDestination);

    /// <summary>Reads a Structured Field Boolean. Browsers following Fetch Metadata send only true or omit the field.</summary>
    public static HttpResult<bool> ReadUser(IEnumerable<string?>? lines, HttpInputLimits? limits = null) =>
        Read<bool>(lines, limits, ParseUser);

    private delegate HttpResult<T> ParseValue<T>(ReadOnlySpan<char> value) where T : struct;

    private static HttpResult<T> Read<T>(IEnumerable<string?>? lines, HttpInputLimits? limits, ParseValue<T> parse)
        where T : struct {
        limits ??= HttpInputLimits.Unlimited;
        if(lines is null)
            return new HttpAbsent();

        long characters = 0;
        long count = 0;
        string? raw = null;
        foreach(string? line in lines) {
            characters += line?.Length ?? 0;
            if(!limits.Allows(characters, ++count))
                return new HttpLimitExceeded();

            raw = line;
        }

        return count == 1
            ? parse(raw.AsSpan().Trim(HttpSyntax.OptionalWhitespace))
            : new HttpInvalid();
    }

    private static HttpResult<FetchSite> ParseSite(ReadOnlySpan<char> value) =>
        ReadToken<FetchSite>(value, value switch {
            "none" => FetchSite.None,
            "same-origin" => FetchSite.SameOrigin,
            "same-site" => FetchSite.SameSite,
            "cross-site" => FetchSite.CrossSite,
            _ => null
        });

    private static HttpResult<FetchMode> ParseMode(ReadOnlySpan<char> value) =>
        ReadToken<FetchMode>(value, value switch {
            "same-origin" => FetchMode.SameOrigin,
            "cors" => FetchMode.Cors,
            "no-cors" => FetchMode.NoCors,
            "navigate" => FetchMode.Navigate,
            "websocket" => FetchMode.WebSocket,
            "webtransport" => FetchMode.WebTransport,
            _ => null
        });

    private static HttpResult<FetchDestination> ParseDestination(ReadOnlySpan<char> value) =>
        ReadToken<FetchDestination>(value, value switch {
            "empty" => FetchDestination.Empty,
            "audio" => FetchDestination.Audio,
            "audioworklet" => FetchDestination.AudioWorklet,
            "document" => FetchDestination.Document,
            "embed" => FetchDestination.Embed,
            "font" => FetchDestination.Font,
            "frame" => FetchDestination.Frame,
            "iframe" => FetchDestination.Iframe,
            "image" => FetchDestination.Image,
            "json" => FetchDestination.Json,
            "manifest" => FetchDestination.Manifest,
            "object" => FetchDestination.Object,
            "paintworklet" => FetchDestination.PaintWorklet,
            "report" => FetchDestination.Report,
            "script" => FetchDestination.Script,
            "serviceworker" => FetchDestination.ServiceWorker,
            "sharedworker" => FetchDestination.SharedWorker,
            "style" => FetchDestination.Style,
            "text" => FetchDestination.Text,
            "track" => FetchDestination.Track,
            "video" => FetchDestination.Video,
            "webidentity" => FetchDestination.WebIdentity,
            "worker" => FetchDestination.Worker,
            "xslt" => FetchDestination.Xslt,
            _ => null
        });

    private static HttpResult<bool> ParseUser(ReadOnlySpan<char> value) =>
        value switch {
            "?1" => new HttpSuccess<bool>(true),
            "?0" => new HttpSuccess<bool>(false),
            _ => new HttpInvalid()
        };

    private static HttpResult<T> ReadToken<T>(ReadOnlySpan<char> raw, T? known) where T : struct {
        if(known is T value)
            return new HttpSuccess<T>(value);

        return IsStructuredToken(raw) ? new HttpUnsupported() : new HttpInvalid();
    }

    // RFC 9651 token starts with an ASCII letter or '*', unlike a bare HTTP field-name token.
    private static bool IsStructuredToken(ReadOnlySpan<char> value) {
        if(value.IsEmpty || (!char.IsAsciiLetter(value[0]) && value[0] != '*'))
            return false;

        foreach(char c in value[1..]) {
            if(!char.IsAsciiLetterOrDigit(c) &&
               c is not ('!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+' or '-' or '.' or '^' or '_' or
                   '\u0060' or '|' or '~' or ':' or '/'))
                return false;
        }

        return true;
    }
}
