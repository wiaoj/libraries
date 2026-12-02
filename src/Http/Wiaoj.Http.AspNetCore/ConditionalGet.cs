using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

/// <summary>GET/HEAD revalidation; the caller establishes resource existence before invoking this helper.</summary>
public static class ConditionalGet {
    private static readonly string NoStoreHeader = CacheControl.NeverStore.ToString();
    public static bool TryHandle(HttpContext context, EntityTag etag, string cacheControl, params ReadOnlySpan<string> varyFields) {
        ArgumentNullException.ThrowIfNull(context);
        if(etag.IsEmpty) throw new ArgumentException("A valid entity-tag is required.", nameof(etag));
        ConditionalGetPolicy.ValidateCacheControl(cacheControl);
        foreach(string field in varyFields) if(!VaryList.IsValidFieldName(field.AsSpan().Trim())) throw new ArgumentException("Invalid HTTP field name.", nameof(varyFields));
        _ = ConditionalRequest.Evaluate(context,true,new RepresentationValidators(etag),PreconditionEvaluationOptions.Default,out var result);
        if(result != PreconditionResult.Continue) {
            context.Response.StatusCode = result == PreconditionResult.NotModified ? StatusCodes.Status304NotModified : StatusCodes.Status412PreconditionFailed;
            context.Response.Headers.ETag = etag.ToString();
            context.Response.Headers.CacheControl = result == PreconditionResult.NotModified ? cacheControl : NoStoreHeader;
            context.Response.Headers.AppendVary(varyFields);
            return true;
        }
        if(ConditionalRequest.IsRead(context.Request.Method)) Register(context.Response, etag, cacheControl, null);
        return false;
    }
    /// <summary>Compatibility facade using the same precondition evaluator. Assumes the resource exists.
    /// Use ConditionalRequest when existence/Last-Modified/limits are available.</summary>
    public static bool TryHandle(HttpContext context, ConditionalGetPolicy policy) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(policy);
        if(ConditionalRequest.TryHandle(context, true, policy)) return true;
        if(ConditionalRequest.IsRead(context.Request.Method)) Register(context.Response, policy.EntityTag, policy.CacheControl, policy.ETagHeader);
        return false;
    }
    private sealed record Stamp(HttpResponse Response, EntityTag Tag, string Cache, string? Formatted);
    private static void Register(HttpResponse response, EntityTag tag, string cache, string? formatted) {
        response.OnStarting(static state => {
            var stamp = (Stamp)state;
            if(stamp.Response.StatusCode == StatusCodes.Status200OK) {
                stamp.Response.Headers.ETag = stamp.Formatted ?? stamp.Tag.ToString();
                stamp.Response.Headers.CacheControl = stamp.Cache;
            }
            return Task.CompletedTask;
        }, new Stamp(response, tag, cache, formatted));
    }
}
