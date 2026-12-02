using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Immutable headers prepared once for an existing representation; safe to share across requests.</summary>
public sealed class ConditionalGetPolicy {
    private readonly string[] _varyFields;
    public ConditionalGetPolicy(EntityTag entityTag, Wiaoj.Http.CacheControl cacheControl, params ReadOnlySpan<string> varyFields)
        : this(entityTag, cacheControl.ToString(), varyFields) { }
    public ConditionalGetPolicy(EntityTag entityTag, string cacheControl, params ReadOnlySpan<string> varyFields) {
        if(entityTag.IsEmpty) throw new ArgumentException("A valid entity-tag is required.", nameof(entityTag));
        ValidateCacheControl(cacheControl);
        var vary = VaryList.Of(varyFields);
        _varyFields = vary.ToArray();
        VaryHeader = vary.ToString();
        EntityTag = entityTag;
        ETagHeader = entityTag.ToString();
        CacheControl = cacheControl;
    }
    public EntityTag EntityTag { get; }
    public string ETagHeader { get; }
    public string CacheControl { get; }
    public string VaryHeader { get; }
    internal ReadOnlySpan<string> VaryFields => _varyFields;
    internal static void ValidateCacheControl(string cacheControl) {
        Preca.ThrowIfNull(cacheControl, static () => new ArgumentNullException(nameof(cacheControl)));
        if(cacheControl.AsSpan().ContainsAnyExceptInRange(' ', '~')) throw new ArgumentException("Invalid Cache-Control header.", nameof(cacheControl));
    }
}
