using Wiaoj.LoadBalancing.Resilience.Internal;

namespace Wiaoj.LoadBalancing.Resilience.DependencyInjection;

// One policy set per exact DI key. Endpoint entries hold only what that endpoint configured, and
// resolution merges them over the pool binding. Configuration order therefore cannot decide whether
// an endpoint inherits a pool pipeline or circuit.
internal sealed class LoadBalancingResiliencePolicySet<TEndpoint> {
    private readonly Lock _gate = new();
    private ResiliencePolicyBinding? _pool;
    private readonly Dictionary<EndpointId, ResiliencePolicyBinding> _endpoints = [];

    public bool HasEndpointPipelineOverrides {
        get {
            using(_gate.EnterScope()) {
                return _endpoints.Values.Any(static endpoint => endpoint.CreatePipeline is not null);
            }
        }
    }

    public ResiliencePolicyBinding? Resolve(EndpointId endpointId) {
        using(_gate.EnterScope()) {
            if(!_endpoints.TryGetValue(endpointId, out ResiliencePolicyBinding? endpoint))
                return _pool;

            // Policy identity, not reference equality of a factory result: only an endpoint's
            // own binding is an override that runs again inside the attempt. This must be set
            // even when the pool configured no pipeline at all.
            bool endpointPipeline = endpoint.CreatePipeline is not null;
            if(_pool is null)
                return endpoint with { PipelineIsEndpointOverride = endpointPipeline };

            return endpoint with {
                CreatePipeline = endpoint.CreatePipeline ?? _pool.CreatePipeline,
                CreateCircuit = endpoint.CreateCircuit ?? _pool.CreateCircuit,
                PipelineIsEndpointOverride = endpointPipeline
            };
        }
    }

    public void Configure(EndpointId? endpointId, ResiliencePolicyBinding seed,
        Func<ResiliencePolicyBinding, ResiliencePolicyBinding> update) {
        using(_gate.EnterScope()) {
            if(endpointId is { } id) {
                ResiliencePolicyBinding current = _endpoints.TryGetValue(id, out ResiliencePolicyBinding? endpoint)
                    ? endpoint : seed;
                _endpoints[id] = update(current);
                return;
            }

            _pool = update(_pool ?? seed);
        }
    }
}
