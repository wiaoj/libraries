using System.Globalization;
using Microsoft.AspNetCore.Http;
using Wiaoj.Preconditions;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Selected response metadata. Mutation preconditions belong before the mutation.</summary>
public readonly record struct ConditionalResponse(bool ResourceExists) {
    public ConditionalGetPolicy? Policy { get; init; }
    public DateTimeOffset? LastModified { get; init; }
    /// <summary>With a policy, apply ETag, Cache-Control, and Vary on a final 200 GET/HEAD.</summary>
    public bool StampSuccessfulRead { get; init; }
}

/// <summary>Invoke after routing, authorization and representation selection, before performing a mutation.</summary>
public static class ConditionalRequest {
    private static readonly string NoStoreHeader = CacheControl.NeverStore.ToString();

    /// <summary>Returns true for a handled 304, 412 or 431. Do not perform the operation or write a body in that case.</summary>
    public static bool TryHandle(HttpContext context, in ConditionalResponse selected, PreconditionEvaluationOptions options) {
        Preca.ThrowIfNull(context, static () => new ArgumentNullException(nameof(context)));
        string requestMethod = context.Request.Method;
        bool read = HttpMethods.IsGet(requestMethod) || HttpMethods.IsHead(requestMethod);
        var method = read ? PreconditionMethod.GetOrHead :
            HttpMethods.IsQuery(requestMethod) ? PreconditionMethod.Query : PreconditionMethod.Other;
        var policy = selected.Policy;
        var validators = new RepresentationValidators {
            EntityTag = policy?.EntityTag ?? default,
            LastModified = selected.LastModified
        };
        var facts = new PreconditionFacts(method, selected.ResourceExists, validators);
        var headers = new AspNetPreconditionHeaders(context.Request.Headers);
        var status = PreconditionEvaluator.TryEvaluate(headers, facts, options, out var result);
        var response = context.Response;
        if(status == HttpParseStatus.LimitExceeded) {
            response.StatusCode = StatusCodes.Status431RequestHeaderFieldsTooLarge;
            return true;
        }
        if(result == PreconditionResult.Continue) {
            if(selected.StampSuccessfulRead && selected.ResourceExists && read && policy is not null) {
                response.OnStarting(static state => {
                    var stamp = (SuccessStamp)state;
                    if(stamp.Response.StatusCode == StatusCodes.Status200OK) {
                        stamp.Response.Headers.ETag = stamp.Policy.ETagHeader;
                        stamp.Response.Headers.CacheControl = stamp.Policy.CacheControl;
                        ApplyVary(stamp.Response.Headers, stamp.Policy);
                    }
                    return Task.CompletedTask;
                }, new SuccessStamp(response, policy));
            }
            return false;
        }

        bool notModified = result == PreconditionResult.NotModified;
        response.StatusCode = notModified ? StatusCodes.Status304NotModified : StatusCodes.Status412PreconditionFailed;
        if(!notModified) response.Headers.CacheControl = NoStoreHeader;
        if(selected.ResourceExists) {
            if(selected.LastModified is { } date) response.Headers.LastModified = date.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);
            if(policy is not null) {
                response.Headers.ETag = policy.ETagHeader;
                if(notModified) response.Headers.CacheControl = policy.CacheControl;
                ApplyVary(response.Headers, policy);
            }
        }
        return true;
    }

    private static void ApplyVary(IHeaderDictionary headers, ConditionalGetPolicy policy) {
        if(headers.Vary.Count == 0) {
            if(policy.VaryHeader.Length > 0) headers.Vary = policy.VaryHeader;
        } else headers.AppendVary(policy.VaryFields);
    }

    private sealed record SuccessStamp(HttpResponse Response, ConditionalGetPolicy Policy);
}
