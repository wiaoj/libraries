using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.DependencyInjection;

internal sealed class LoadBalancingPoolBuilder<TEndpoint>(IServiceCollection services, object? serviceKey)
    : ILoadBalancingPoolBuilder<TEndpoint>, ILoadBalancingRegistrationSite {
    private readonly object _gate = new();
    private HashSet<EndpointId> _ids = new();
    private List<EndpointBuilder> _endpoints = new();
    private EndpointPoolOptions _poolOptions = EndpointPoolOptions.Default;
    private LoadBalancerOptions<TEndpoint> _selectorOptions = LoadBalancerOptions<TEndpoint>.Default;
    private Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> _createPolicy = static _ => new RoundRobinPolicy<TEndpoint>();
    private Snapshot? _snapshot;

    public object? ServiceKey { get; } = serviceKey;
    IServiceCollection ILoadBalancingRegistrationSite.Services => Services;
    EndpointId? ILoadBalancingRegistrationSite.EndpointId => null;
    void ILoadBalancingRegistrationSite.ThrowIfFrozen() => CheckOpen();

    // Sibling adapter packages reach this through InternalsVisibleTo so their builder extensions can
    // publish registration-local services without widening the public pool/endpoint contracts.
    internal IServiceCollection Services { get; } = services;

    public ILoadBalancingEndpointBuilder<TEndpoint> AddEndpoint(EndpointId id, TEndpoint endpoint) =>
        AddEndpointCore(id, endpoint, null);

    public ILoadBalancingPoolBuilder<TEndpoint> AddEndpoint(
        EndpointId id, TEndpoint endpoint, Action<ILoadBalancingEndpointBuilder<TEndpoint>> configure) {
        Preca.ThrowIfNull(configure);
        AddEndpointCore(id, endpoint, configure);
        return this;
    }

    private EndpointBuilder AddEndpointCore(
        EndpointId id, TEndpoint endpoint, Action<ILoadBalancingEndpointBuilder<TEndpoint>>? configure) {
        var builder = new EndpointBuilder(this, new EndpointDefinition<TEndpoint>(id, endpoint));
        lock(_gate) {
            CheckOpen();
            CheckDuplicate();
            if(configure is null) {
                Add();
                return builder;
            }
        }
        // Do not hold the owner lock across arbitrary application code. A throwing callback
        // publishes no endpoint and does not reserve its identity.
        configure(builder);
        lock(_gate) {
            CheckOpen();
            CheckDuplicate();
            Add();
            return builder;
        }

        void CheckDuplicate() => Preca.ThrowIf(_ids.Contains(id),
            () => new ArgumentException($"The endpoint ID '{id}' is already registered in this pool.", nameof(id)));

        void Add() {
            _ids.Add(id);
            _endpoints.Add(builder);
        }
    }

    public ILoadBalancingPoolBuilder<TEndpoint> ConfigurePool(EndpointPoolOptions options) {
        Preca.ThrowIfNull(options);
        lock(_gate) {
            CheckOpen();
            _poolOptions = options;
        }
        return this;
    }

    public ILoadBalancingPoolBuilder<TEndpoint> ConfigureSelector(LoadBalancerOptions<TEndpoint> options) {
        Preca.ThrowIfNull(options);
        lock(_gate) {
            CheckOpen();
            _selectorOptions = options;
        }
        return this;
    }

    public ILoadBalancingPoolBuilder<TEndpoint> UsePolicy(Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> createPolicy) {
        Preca.ThrowIfNull(createPolicy);
        lock(_gate) {
            CheckOpen();
            _createPolicy = createPolicy;
        }
        return this;
    }

    internal Snapshot Freeze() {
        lock(_gate) {
            if(_snapshot is not null)
                return _snapshot;
            var endpoints = new EndpointDefinition<TEndpoint>[_endpoints.Count];
            for(int index = 0; index < endpoints.Length; index++)
                endpoints[index] = _endpoints[index].Definition;
            _snapshot = new(endpoints, _poolOptions, _selectorOptions, _createPolicy);
            _ids = [];
            _endpoints = [];
            return _snapshot;
        }
    }

    private void CheckOpen() => Preca.ThrowIf(_snapshot is not null,
        static () => new InvalidOperationException("The load-balancing pool registration is already frozen."));

    internal sealed record Snapshot(EndpointDefinition<TEndpoint>[] Endpoints, EndpointPoolOptions PoolOptions,
        LoadBalancerOptions<TEndpoint> SelectorOptions, Func<IServiceProvider, ILoadBalancingPolicy<TEndpoint>> CreatePolicy);

    internal sealed class EndpointBuilder(LoadBalancingPoolBuilder<TEndpoint> pool, EndpointDefinition<TEndpoint> definition)
        : ILoadBalancingEndpointBuilder<TEndpoint>, ILoadBalancingRegistrationSite {
        internal LoadBalancingPoolBuilder<TEndpoint> Owner => pool;
        public object? ServiceKey => pool.ServiceKey;
        public EndpointId Id { get; } = definition.Id;
        public TEndpoint Endpoint { get; } = definition.Endpoint;
        internal EndpointDefinition<TEndpoint> Definition { get; private set; } = definition;
        IServiceCollection ILoadBalancingRegistrationSite.Services => pool.Services;
        EndpointId? ILoadBalancingRegistrationSite.EndpointId => Id;
        void ILoadBalancingRegistrationSite.ThrowIfFrozen() => pool.CheckOpen();

        public ILoadBalancingEndpointBuilder<TEndpoint> WithWeight(int weight) {
            lock(pool._gate) {
                pool.CheckOpen();
                Definition = Definition with { Weight = weight };
            }
            return this;
        }

        public ILoadBalancingEndpointBuilder<TEndpoint> WithEnabled(bool enabled) {
            lock(pool._gate) {
                pool.CheckOpen();
                Definition = Definition with { IsEnabled = enabled };
            }
            return this;
        }

        public ILoadBalancingEndpointBuilder<TEndpoint> WithMaxInFlight(int maxInFlight) {
            Preca.ThrowIfLessThan(maxInFlight, 1, nameof(maxInFlight));
            lock(pool._gate) {
                pool.CheckOpen();
                Definition = Definition with { MaxInFlight = maxInFlight };
            }
            return this;
        }
    }
}
