using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting.AspNetCore;

internal abstract class RequestPolicyMetadata {
    internal abstract string Kind { get; }

    internal abstract ValueTask<ConcurrencyAcquisition> AcquireAsync(HttpContext context, int cost);
}

internal sealed class MixedRequestPolicyMetadata<TRequest>(Func<HttpContext, TRequest> select) : RequestPolicyMetadata
    where TRequest : notnull {
    internal override string Kind => "request";

    internal override ValueTask<ConcurrencyAcquisition> AcquireAsync(HttpContext context, int cost) =>
        context.RequestServices.GetRequiredService<IRequestLimiter<TRequest>>()
            .TryAcquireAsync(select(context), cost, context.RequestAborted);
}

internal sealed class ConcurrencyPolicyMetadata<TRequest>(Func<HttpContext, TRequest> select) : RequestPolicyMetadata
    where TRequest : notnull {
    internal override string Kind => "concurrency";

    internal override ValueTask<ConcurrencyAcquisition> AcquireAsync(HttpContext context, int cost) =>
        ValueTask.FromResult(context.RequestServices.GetRequiredService<IConcurrencyLimiter<TRequest>>()
            .TryAcquire(select(context), context.RequestAborted));
}

internal sealed record NamedEndpointPolicy(string Name);

internal sealed class ExplicitRateLimitExemption;
