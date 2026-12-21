using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting.AspNetCore;

/// <summary>
/// Binds an endpoint to a typed local-concurrency policy.
/// </summary>
/// <typeparam name="TRequest">The request projected from the HTTP context.</typeparam>
internal sealed class ConcurrencyPolicyMetadata<TRequest>(Func<HttpContext, TRequest> select) : RequestPolicyMetadata
    where TRequest : notnull {
    internal override string Kind => "concurrency";

    internal override ValueTask<ConcurrencyAcquisition> AcquireAsync(HttpContext context, int cost) =>
        ValueTask.FromResult(context.RequestServices.GetRequiredService<IConcurrencyLimiter<TRequest>>()
            .TryAcquire(select(context), context.RequestAborted));
}
