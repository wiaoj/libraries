using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Explicit cache metadata, independent of representation validators. Prepare once and reuse.</summary>
public sealed class ResponseCachePolicy {
    private CacheControl _cacheControl;
    private VaryList _vary = VaryList.Empty;
    public CacheControl CacheControl {
        get => _cacheControl;
        init { _cacheControl = value; CacheControlHeader = value.ToString(); }
    }
    public VaryList Vary {
        get => _vary;
        init {
            Preca.ThrowIfNull(value, static () => new ArgumentNullException(nameof(value)));
            _vary = value;
        }
    }
    internal string CacheControlHeader { get; private init; } = string.Empty;
}
