#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.AspNetCore.Http;
#pragma warning restore IDE0130

using Wiaoj.Http;
using Wiaoj.Http.AspNetCore;

public static class ConditionalReadExtensions {
    /// <summary>Handles a conditional GET or HEAD for an existing, already selected representation.</summary>
    /// <remarks>Call after authorization and before the response starts. On a final 200, applies the policy headers.</remarks>
    /// <returns>True if the response was handled and the caller must not write the normal body.</returns>
    public static bool TryHandleConditionalGetOrHead(this HttpContext context, ConditionalGetPolicy policy) =>
        TryHandleConditionalGetOrHead(context, policy, PreconditionEvaluationOptions.Default);

    /// <inheritdoc cref="TryHandleConditionalGetOrHead(HttpContext, ConditionalGetPolicy)"/>
    public static bool TryHandleConditionalGetOrHead(this HttpContext context, ConditionalGetPolicy policy,
        PreconditionEvaluationOptions options) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(policy);
        string method = context.Request.Method;
        if(!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method))
            throw new InvalidOperationException("Conditional reads require GET or HEAD.");
        return ConditionalRequest.TryHandle(context, new ConditionalResponse(true) {
            Policy = policy,
            StampSuccessfulRead = true
        }, options);
    }
}
