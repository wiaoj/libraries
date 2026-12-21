namespace Wiaoj.LoadBalancing;

/// <summary>
/// Binds RateLimiting policies to one load-balancing pool or endpoint registration.
/// </summary>
/// <remarks>
/// The parent registration identity is supplied by the adapter, so a callback never repeats
/// its DI key or endpoint ID. A logical or workload policy is evaluated once before selection;
/// an endpoint policy is evaluated for each selected candidate and may reselect after a refusal.
/// Named references use <see cref="Wiaoj.RateLimiting.IRateLimiter"/>; typed references use
/// <see cref="Wiaoj.RateLimiting.IRequestLimiter{TRequest}"/> or
/// <see cref="Wiaoj.RateLimiting.IConcurrencyLimiter{TRequest}"/>. The RateLimiting package owns
/// partition and condition evaluation; this builder only binds a reference.
/// The concurrency and workload methods are additive interface members: a custom
/// implementation of this builder must implement them.
/// </remarks>
public interface ILoadBalancingRateLimitingBuilder<TEndpoint> {
    /// <summary>The exact parent DI service key, or null for an unkeyed registration.</summary>
    object? ServiceKey { get; }

    /// <summary>The parent endpoint ID for an endpoint callback, or null for a pool callback.</summary>
    EndpointId? EndpointId { get; }

    /// <summary>Binds a named logical policy, evaluated once before endpoint selection.</summary>
    ILoadBalancingRateLimitingBuilder<TEndpoint> UseLogicalPolicy(string policyName);

    /// <summary>Binds a named endpoint policy, evaluated on each selected candidate.</summary>
    ILoadBalancingRateLimitingBuilder<TEndpoint> UseEndpointPolicy(string policyName);

    /// <summary>Binds a typed logical policy, deriving its request from the operation context.</summary>
    ILoadBalancingRateLimitingBuilder<TEndpoint> UseLogicalPolicy<TRequest>(
        Func<LoadBalancingContext, TRequest> selectRequest) where TRequest : notnull;

    /// <summary>Binds a typed endpoint policy, deriving its request from the selected endpoint.</summary>
    ILoadBalancingRateLimitingBuilder<TEndpoint> UseEndpointPolicy<TRequest>(
        Func<TEndpoint, EndpointId, TRequest> selectRequest) where TRequest : notnull;

    /// <summary>Binds a standalone local concurrency policy, evaluated once before endpoint selection.</summary>
    /// <remarks>The policy is the registered <see cref="Wiaoj.RateLimiting.IConcurrencyLimiter{TRequest}"/>.
    /// Its permit is held until the acquired lease is disposed.</remarks>
    ILoadBalancingRateLimitingBuilder<TEndpoint> UseConcurrencyPolicy<TRequest>(
        Func<LoadBalancingContext, TRequest> selectRequest) where TRequest : notnull;

    /// <summary>Binds a mixed time-quota and concurrency policy, evaluated once before endpoint selection.</summary>
    /// <remarks>The policy is the registered <see cref="Wiaoj.RateLimiting.IRequestLimiter{TRequest}"/>.
    /// Its concurrency permit is owned by the acquired lease. A time debit already committed is
    /// not refunded when endpoint admission or later work refuses.</remarks>
    ILoadBalancingRateLimitingBuilder<TEndpoint> UseWorkloadPolicy<TRequest>(
        Func<LoadBalancingContext, TRequest> selectRequest) where TRequest : notnull;
}
