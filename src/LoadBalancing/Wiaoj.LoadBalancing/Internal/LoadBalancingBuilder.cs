using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.LoadBalancing.Internal;

internal sealed class LoadBalancingBuilder(IServiceCollection services) : ILoadBalancingBuilder {
    public IServiceCollection Services { get; } = services;
}
