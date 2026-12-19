using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.LoadBalancing.DependencyInjection;

internal sealed class LoadBalancingBuilder(IServiceCollection services) : ILoadBalancingBuilder {
    public IServiceCollection Services { get; } = services;
}
