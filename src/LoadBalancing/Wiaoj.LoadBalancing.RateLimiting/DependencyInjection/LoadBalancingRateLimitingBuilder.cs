namespace Wiaoj.LoadBalancing.DependencyInjection;

internal sealed class LoadBalancingRateLimitingBuilder<TEndpoint>(
    LoadBalancingRateLimitingRegistration<TEndpoint> staged,
    object? serviceKey,
    EndpointId? endpointId) : ILoadBalancingRateLimitingBuilder<TEndpoint> {
    public object? ServiceKey { get; } = serviceKey;
    public EndpointId? EndpointId { get; } = endpointId;

    public ILoadBalancingRateLimitingBuilder<TEndpoint> UseLogicalPolicy(string policyName) {
        EnsurePoolLevel();
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        staged.SetLogical(new NamedQuotaBinding<TEndpoint>(policyName));
        return this;
    }

    public ILoadBalancingRateLimitingBuilder<TEndpoint> UseEndpointPolicy(string policyName) {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        staged.SetEndpoint(new NamedQuotaBinding<TEndpoint>(policyName), EndpointId);
        return this;
    }

    public ILoadBalancingRateLimitingBuilder<TEndpoint> UseLogicalPolicy<TRequest>(
        Func<LoadBalancingContext, TRequest> selectRequest) where TRequest : notnull {
        EnsurePoolLevel();
        ArgumentNullException.ThrowIfNull(selectRequest);
        staged.SetLogical(new TypedLogicalQuotaBinding<TEndpoint, TRequest>(selectRequest));
        return this;
    }

    public ILoadBalancingRateLimitingBuilder<TEndpoint> UseEndpointPolicy<TRequest>(
        Func<TEndpoint, EndpointId, TRequest> selectRequest) where TRequest : notnull {
        ArgumentNullException.ThrowIfNull(selectRequest);
        staged.SetEndpoint(new TypedEndpointQuotaBinding<TEndpoint, TRequest>(selectRequest), EndpointId);
        return this;
    }

    public ILoadBalancingRateLimitingBuilder<TEndpoint> UseConcurrencyPolicy<TRequest>(
        Func<LoadBalancingContext, TRequest> selectRequest) where TRequest : notnull {
        EnsurePoolLevel();
        ArgumentNullException.ThrowIfNull(selectRequest);
        staged.SetWorkload(new TypedConcurrencyWorkloadBinding<TEndpoint, TRequest>(selectRequest));
        return this;
    }

    public ILoadBalancingRateLimitingBuilder<TEndpoint> UseWorkloadPolicy<TRequest>(
        Func<LoadBalancingContext, TRequest> selectRequest) where TRequest : notnull {
        EnsurePoolLevel();
        ArgumentNullException.ThrowIfNull(selectRequest);
        staged.SetWorkload(new TypedRequestWorkloadBinding<TEndpoint, TRequest>(selectRequest));
        return this;
    }

    private void EnsurePoolLevel() {
        if(EndpointId is not null)
            throw new InvalidOperationException("A logical policy belongs to the pool registration, not a single endpoint.");
    }
}
