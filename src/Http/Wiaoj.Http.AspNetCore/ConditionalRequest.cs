using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Wiaoj.Http.AspNetCore;

/// <summary>Invoke after routing, authorization and representation selection. A true result selects 304/412,
/// or 431 if configured header limits are exceeded; stop writing the response.</summary>
public static class ConditionalRequest {
    private static readonly string NoStoreHeader = CacheControl.NeverStore.ToString();
    public static bool TryHandle(HttpContext context, bool resourceExists) => TryHandleCore(context,resourceExists,default,PreconditionEvaluationOptions.Default);
    public static bool TryHandle(HttpContext context, bool resourceExists, PreconditionEvaluationOptions options) => TryHandleCore(context,resourceExists,default,options);
    public static bool TryHandle(HttpContext context, bool resourceExists, DateTimeOffset lastModified) => TryHandleCore(context,resourceExists,new RepresentationValidators(lastModified),PreconditionEvaluationOptions.Default);
    public static bool TryHandle(HttpContext context, bool resourceExists, DateTimeOffset lastModified, PreconditionEvaluationOptions options) => TryHandleCore(context,resourceExists,new RepresentationValidators(lastModified),options);
    public static bool TryHandle(HttpContext context, bool resourceExists, ConditionalGetPolicy policy) => TryHandle(context,resourceExists,policy,PreconditionEvaluationOptions.Default);
    public static bool TryHandle(HttpContext context, bool resourceExists, ConditionalGetPolicy policy, PreconditionEvaluationOptions options) {
        ArgumentNullException.ThrowIfNull(policy);
        return TryHandleWithPolicy(context,resourceExists,policy,new RepresentationValidators(policy.EntityTag),options);
    }
    public static bool TryHandle(HttpContext context, bool resourceExists, ConditionalGetPolicy policy, DateTimeOffset lastModified) => TryHandle(context,resourceExists,policy,lastModified,PreconditionEvaluationOptions.Default);
    public static bool TryHandle(HttpContext context, bool resourceExists, ConditionalGetPolicy policy, DateTimeOffset lastModified, PreconditionEvaluationOptions options) {
        ArgumentNullException.ThrowIfNull(policy);
        return TryHandleWithPolicy(context,resourceExists,policy,new RepresentationValidators(policy.EntityTag,lastModified),options);
    }
    private static bool TryHandleWithPolicy(HttpContext context, bool resourceExists, ConditionalGetPolicy policy, RepresentationValidators validators, PreconditionEvaluationOptions options) {
        bool handled=TryHandleCore(context,resourceExists,validators,options);
        if(handled && resourceExists && context.Response.StatusCode is StatusCodes.Status304NotModified or StatusCodes.Status412PreconditionFailed) Apply(context.Response,policy);
        return handled;
    }
    private static bool TryHandleCore(HttpContext context, bool resourceExists, RepresentationValidators validators, PreconditionEvaluationOptions options) {
        ArgumentNullException.ThrowIfNull(context);
        var status = Evaluate(context,resourceExists,validators,options,out var result);
        if(status == HttpParseStatus.LimitExceeded) { context.Response.StatusCode = StatusCodes.Status431RequestHeaderFieldsTooLarge; return true; }
        if(result == PreconditionResult.Continue) return false;
        context.Response.StatusCode = result == PreconditionResult.NotModified ? StatusCodes.Status304NotModified : StatusCodes.Status412PreconditionFailed;
        if(result == PreconditionResult.PreconditionFailed) context.Response.Headers.CacheControl = NoStoreHeader;
        if(resourceExists && validators.LastModified is { } date) context.Response.Headers.LastModified = date.ToUniversalTime().ToString("r", CultureInfo.InvariantCulture);
        return true;
    }
    internal static HttpParseStatus Evaluate(HttpContext context, bool exists, RepresentationValidators validators, PreconditionEvaluationOptions options, out PreconditionResult result) {
        var conditions=new AspNetPreconditionHeaders(context.Request.Headers);
        return PreconditionEvaluator.TryEvaluate(conditions,out result,IsRead(context.Request.Method),exists,validators,options);
    }
    internal static bool IsRead(string method) => HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
    internal static void Apply(HttpResponse response, ConditionalGetPolicy policy) {
        response.Headers.ETag = policy.ETagHeader;
        response.Headers.CacheControl = response.StatusCode==StatusCodes.Status412PreconditionFailed ? NoStoreHeader : policy.CacheControl;
        if(response.Headers.Vary.Count == 0) {
            if(policy.VaryHeader.Length > 0) response.Headers.Vary = policy.VaryHeader;
        } else response.Headers.AppendVary(policy.VaryFields);
    }
}
