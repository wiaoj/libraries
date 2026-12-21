using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience.Internal;

// The binding stores factory delegates rather than resolved policies so a builder callback can run
// before the service provider exists. Resolution stays in the executor.
internal sealed record ResiliencePolicyBinding(
    string ScopePrefix,
    Func<IServiceProvider, IResiliencePipeline>? CreatePipeline = null,
    Func<IServiceProvider, ICircuitBreaker>? CreateCircuit = null,
    bool PipelineIsEndpointOverride = false) {
    public string KeyFor(EndpointId endpointId) =>
        LoadBalancingResilienceScope.EndpointKey(ScopePrefix, endpointId);

    public ResiliencePolicyBinding WithPipeline(Func<IServiceProvider, IResiliencePipeline> createPipeline) =>
        this with { CreatePipeline = createPipeline };

    public ResiliencePolicyBinding WithCircuit(Func<IServiceProvider, ICircuitBreaker> createCircuit) =>
        this with { CreateCircuit = createCircuit };
}
