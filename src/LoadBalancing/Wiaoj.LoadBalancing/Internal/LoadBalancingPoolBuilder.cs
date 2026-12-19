using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Internal;

internal sealed class LoadBalancingPoolBuilder<TEndpoint>(object? serviceKey) : ILoadBalancingPoolBuilder<TEndpoint> {
    private readonly HashSet<EndpointId> _ids = new();
    private readonly List<EndpointDefinition<TEndpoint>> _endpoints = new();

    public object? ServiceKey { get; } = serviceKey;
    internal EndpointPoolOptions PoolOptions { get; private set; } = EndpointPoolOptions.Default;
    internal LoadBalancerOptions<TEndpoint> SelectorOptions { get; private set; } = LoadBalancerOptions<TEndpoint>.Default;
    internal Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> CreatePolicy { get; private set; } =
        static _ => new RoundRobinPolicy<TEndpoint>();

    public ILoadBalancingPoolBuilder<TEndpoint> AddEndpoint(
        EndpointId id, TEndpoint endpoint, Action<ILoadBalancingEndpointBuilder<TEndpoint>>? configure = null) {
        var definition = new EndpointDefinition<TEndpoint>(id, endpoint);
        ThrowIfDuplicate();
        if(configure is not null) {
            var settings = new EndpointBuilder(ServiceKey, definition);
            configure(settings);
            definition = settings.Definition;
            ThrowIfDuplicate();
        }
        _ids.Add(id);
        _endpoints.Add(definition);
        return this;

        void ThrowIfDuplicate() => Preca.ThrowIf(_ids.Contains(id),
            () => new ArgumentException($"The endpoint ID '{id}' is already registered in this pool.", nameof(id)));
    }

    public ILoadBalancingPoolBuilder<TEndpoint> ConfigurePool(EndpointPoolOptions options) {
        Preca.ThrowIfNull(options);
        PoolOptions = options;
        return this;
    }

    public ILoadBalancingPoolBuilder<TEndpoint> ConfigureSelector(LoadBalancerOptions<TEndpoint> options) {
        Preca.ThrowIfNull(options);
        SelectorOptions = options;
        return this;
    }

    public ILoadBalancingPoolBuilder<TEndpoint> UsePolicy(Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy) {
        Preca.ThrowIfNull(createPolicy);
        CreatePolicy = createPolicy;
        return this;
    }

    internal EndpointDefinition<TEndpoint>[] Snapshot() => [.. _endpoints];

    private sealed class EndpointBuilder(object? serviceKey, EndpointDefinition<TEndpoint> definition)
        : ILoadBalancingEndpointBuilder<TEndpoint> {
        public object? ServiceKey { get; } = serviceKey;
        public EndpointId Id => Definition.Id;
        public TEndpoint Endpoint => Definition.Endpoint;
        internal EndpointDefinition<TEndpoint> Definition { get; private set; } = definition;

        public ILoadBalancingEndpointBuilder<TEndpoint> WithWeight(int weight) {
            Definition = Definition with { Weight = weight };
            return this;
        }

        public ILoadBalancingEndpointBuilder<TEndpoint> WithEnabled(bool enabled) {
            Definition = Definition with { IsEnabled = enabled };
            return this;
        }
    }
}
