using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Resilience.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.DependencyInjection;

internal sealed class LoadBalancingResilienceBuilder<TEndpoint>(
    LoadBalancingResiliencePolicySet<TEndpoint> policies, object? serviceKey, EndpointId? endpointId)
    : ILoadBalancingResilienceBuilder<TEndpoint> {
    private readonly ResiliencePolicyBinding _seed =
        new(LoadBalancingResilienceScope.ForServiceKey(serviceKey));

    public ILoadBalancingResilienceBuilder<TEndpoint> UsePipeline(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Configure(binding => binding.WithPipeline(
            provider => provider.GetRequiredService<IResiliencePipelineFactory>().Create(policyName)));
        return this;
    }

    public ILoadBalancingResilienceBuilder<TEndpoint> UsePipeline<TPolicy>() where TPolicy : notnull {
        Configure(binding => binding.WithPipeline(
            provider => provider.GetRequiredService<IResiliencePipeline<TPolicy>>()));
        return this;
    }

    public ILoadBalancingResilienceBuilder<TEndpoint> UseCircuitBreaker(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Configure(binding => binding.WithCircuit(
            provider => provider.GetRequiredService<ICircuitBreakerFactory>().Create(policyName)));
        return this;
    }

    public ILoadBalancingResilienceBuilder<TEndpoint> UseCircuitBreaker<TPolicy>() where TPolicy : notnull {
        Configure(binding => binding.WithCircuit(
            provider => provider.GetRequiredService<ICircuitBreaker<TPolicy>>()));
        return this;
    }

    private void Configure(Func<ResiliencePolicyBinding, ResiliencePolicyBinding> update) =>
        policies.Configure(endpointId, _seed, update);
}
