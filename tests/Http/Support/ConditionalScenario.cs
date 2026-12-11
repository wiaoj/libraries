using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

// Test-only setup for the existing protocol/transport matrix. Every evaluation uses the public adapter.
internal sealed class ConditionalScenario {
    public ConditionalScenario(EntityTag tag, CacheControl cache, params ReadOnlySpan<string> vary) {
        Representation = HttpRepresentation.Existing(tag);
        Cache = new ResponseCachePolicy { CacheControl = cache, Vary = VaryList.Of(vary) };
    }
    public ConditionalScenario(EntityTag tag, string cache, params ReadOnlySpan<string> vary)
        : this(tag, ParseCache(cache), vary) { }
    private static CacheControl ParseCache(string value) {
        try { return Wiaoj.Http.CacheControl.Parse(value); }
        catch(FormatException error) { throw new ArgumentException("Invalid cache policy.", nameof(value), error); }
    }
    public HttpRepresentation Representation { get; }
    public ResponseCachePolicy Cache { get; }
    public EntityTag EntityTag => Representation.EntityTag!.Value;
    public string ETagHeader => Representation.EntityTagHeader!;
    public string CacheControl => Cache.CacheControl.ToString();
    public string VaryHeader => Cache.Vary.ToString();
    public static bool Handle(HttpContext context, in ScenarioResponse selected, HttpPreconditionOptions options) {
        var representation = !selected.ResourceExists ? HttpRepresentation.Missing : selected.LastModified is null && selected.Policy is not null
            ? selected.Policy.Representation : HttpRepresentation.Existing(selected.Policy?.EntityTag, selected.LastModified);
        return context.HandlePreconditions(representation, selected.Policy?.Cache, options).IsHandled;
    }
}
internal readonly record struct ScenarioResponse(bool ResourceExists) {
    public ConditionalScenario? Policy { get; init; }
    public DateTimeOffset? LastModified { get; init; }
}
