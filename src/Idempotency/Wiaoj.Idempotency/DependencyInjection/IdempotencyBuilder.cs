using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Idempotency.DependencyInjection;

internal sealed class IdempotencyBuilder : IIdempotencyBuilder {
    internal IdempotencyBuilder(IServiceCollection services) => Services = services;

    public IServiceCollection Services { get; }
}
