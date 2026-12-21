using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting.AspNetCore;

/// <summary>
/// Binds an endpoint to a typed request policy that combines a time quota and local concurrency.
/// </summary>
/// <typeparam name="TRequest">The request projected from the HTTP context.</typeparam>
internal sealed class MixedRequestPolicyMetadata<TRequest>(Func<HttpContext, TRequest> select) : RequestPolicyMetadata
    where TRequest : notnull {
    internal override string Kind => "request";

    internal override ValueTask<ConcurrencyAcquisition> AcquireAsync(HttpContext context, int cost) =>
        context.RequestServices.GetRequiredService<IRequestLimiter<TRequest>>()
            .TryAcquireAsync(select(context), cost, context.RequestAborted);
}
