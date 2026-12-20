using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>
/// Configures the Resilience policy references for one load-balancing pool or endpoint registration.
/// </summary>
/// <remarks>
/// <para>
/// This adapter owns only the binding between LoadBalancing identities and Resilience policies. Circuit
/// breakers, deadlines, retry budgets and fallbacks stay owned by <c>Wiaoj.Resilience</c>; bind them through
/// a named or strongly-typed <see cref="IResiliencePipeline"/> reference, or bind a circuit breaker directly
/// for endpoint admission.
/// </para>
/// <para>
/// Inline pipeline composition through <see cref="IResiliencePipelineBuilder"/> is deliberately deferred.
/// This adapter never adds automatic retries, fallback writes, hedging or coalescing of its own.
/// </para>
/// </remarks>
public interface ILoadBalancingResilienceBuilder<TEndpoint> {
    /// <summary>Binds the named Resilience pipeline used around dispatched work.</summary>
    ILoadBalancingResilienceBuilder<TEndpoint> UsePipeline(string policyName);

    /// <summary>Binds the strongly-typed Resilience pipeline used around dispatched work.</summary>
    ILoadBalancingResilienceBuilder<TEndpoint> UsePipeline<TPolicy>() where TPolicy : notnull;

    /// <summary>Binds a named circuit breaker for endpoint admission and outcome reporting.</summary>
    ILoadBalancingResilienceBuilder<TEndpoint> UseCircuitBreaker(string policyName);

    /// <summary>Binds a strongly-typed circuit breaker for endpoint admission and outcome reporting.</summary>
    ILoadBalancingResilienceBuilder<TEndpoint> UseCircuitBreaker<TPolicy>() where TPolicy : notnull;
}
