using Microsoft.AspNetCore.Http;
using System.Net.Http;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Applies an evaluated conditional outcome. IsHandled means the normal operation must stop.</summary>
public readonly record struct ConditionalHandling(HttpPreconditionOutcome Outcome) {
    public bool IsHandled => Outcome switch {
        HttpPreconditionOutcome.Continue => false,
        HttpPreconditionOutcome.Uninitialized => throw new InvalidOperationException("No conditional outcome has been evaluated."),
        _ => true
    };
}

public static class HttpContextExtensions {
    private static readonly string NoStore = CacheControl.NeverStore.ToString();

    /// <summary>Call after authorization and representation selection, before writing a response or mutating state.</summary>
    /// <remarks>On continuation, stamps selected metadata only on a final 200 GET/HEAD. Does not infer cache visibility.</remarks>
    public static ConditionalHandling HandlePreconditions(this HttpContext context, HttpRepresentation representation,
        ResponseCachePolicy? cache = null, HttpPreconditionOptions? options = null) {
        ArgumentNullException.ThrowIfNull(context);
        if(context.Response.HasStarted) throw new InvalidOperationException("Conditional requests must be evaluated before the response starts.");
        var headers = new AspNetPreconditionHeaders(context.Request.Headers);
        var evaluation = HttpPreconditions.Evaluate(headers, HttpMethod.Parse(context.Request.Method), representation, options);
        var outcome = evaluation.Outcome;
        var response = context.Response;
        bool read = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
        if(outcome == HttpPreconditionOutcome.Continue) {
            if(read && representation.Exists) {
                response.OnStarting(static state => {
                    var stamp = (SuccessStamp)state;
                    if(stamp.Response.StatusCode == StatusCodes.Status200OK)
                        ApplyMetadata(stamp.Response, stamp.Representation, stamp.Cache, true);
                    return Task.CompletedTask;
                }, new SuccessStamp(response, representation, cache));
            }
        } else if(outcome == HttpPreconditionOutcome.LimitExceeded) {
            response.StatusCode = StatusCodes.Status431RequestHeaderFieldsTooLarge;
        } else {
            bool notModified = outcome == HttpPreconditionOutcome.NotModified;
            response.StatusCode = notModified ? StatusCodes.Status304NotModified : StatusCodes.Status412PreconditionFailed;
            if(!notModified) response.Headers.CacheControl = NoStore;
            if(representation.Exists) ApplyMetadata(response, representation, cache, notModified);
        }
        return new(outcome);
    }

    private static void ApplyMetadata(HttpResponse response, HttpRepresentation representation, ResponseCachePolicy? cache, bool writeCache) {
        if(representation.EntityTagHeader is { } tag) response.Headers.ETag = tag;
        if(representation.LastModifiedHeader is { } modified) response.Headers.LastModified = modified;
        if(cache is null) return;
        if(writeCache && cache.CacheControlHeader.Length != 0) response.Headers.CacheControl = cache.CacheControlHeader;
        if(cache.Vary.Count != 0) response.Headers.AppendVary(cache.Vary);
    }

    private sealed record SuccessStamp(HttpResponse Response, HttpRepresentation Representation, ResponseCachePolicy? Cache);
}
