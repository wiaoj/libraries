using System.Globalization;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting;

namespace Wiaoj.LoadBalancing.RateLimiting;

/// <summary>An endpoint policy refusal, separate from capacity and execution outcomes.</summary>
public readonly record struct EndpointRateLimitRejected(EndpointId EndpointId, RateLimitRejection Rejection);

/// <summary>The outcome of one operation guarded by an endpoint quota.</summary>
public readonly union EndpointRateLimitedExecutionResult<TResult>(
    LoadBalancingExecutionResult<TResult>, EndpointRateLimitRejected);

/// <summary>Runs one attempt with a dedicated named endpoint quota and a configured async selector.</summary>
public sealed class NamedEndpointRateLimitedExecutor<TEndpoint> {
    private readonly LoadBalancingExecutor<TEndpoint> _executor;
    private readonly IRateLimiter _limiter;
    private readonly string _policyName;
    private readonly string _poolKeyPrefix;

    /// <summary>Binds a selector and a policy dedicated to endpoint quota; the selector owns its persistent pool ID.</summary>
    public NamedEndpointRateLimitedExecutor(AsyncLoadBalancer<TEndpoint> selector, IRateLimiter limiter,
        string policyName, TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(selector);
        Preca.ThrowIfNull(limiter);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        _executor = new(selector, timeProvider);
        _limiter = limiter;
        _policyName = policyName;
        string pool = selector.PoolId.Value;
        _poolKeyPrefix = string.Create(CultureInfo.InvariantCulture, $"wiaoj-lb:endpoint:v1:{pool.Length}:{pool}");
    }

    /// <summary>Acquires one authoritative lease, applies its endpoint quota, then dispatches only on a grant.</summary>
    /// <remarks>
    /// Quota, admission and work share one deadline. Quota decisions do not retry or reselect. Confirmed debits
    /// remain spent. Only for non-owning result values, with provider resources alive until physical work settles.
    /// </remarks>
    public ValueTask<EndpointRateLimitedExecutionResult<TResult>> ExecuteOnceAsync<TResult>(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) =>
        _executor.ExecuteOnceWithEndpointCheckAsync<TResult, RateLimitRejection, EndpointRateLimitedExecutionResult<TResult>>(
            context, attemptId, timeout, CheckAsync, operation, static result => result,
            static (endpoint, rejection) => new EndpointRateLimitRejected(endpoint, rejection), cancellationToken);

    private async ValueTask<EndpointCheckDecision<RateLimitRejection>> CheckAsync(EndpointId id, CancellationToken token) {
        // This prefix already contains the exact length of the trusted pool identity; the remainder is the endpoint.
        var decision = await _limiter.TryAcquireAsync(_policyName, _poolKeyPrefix + id.Value, 1, token).ConfigureAwait(false);
        if(decision.TryGetValue(out RateLimitRejection rejection))
            return new EndpointCheckRejected<RateLimitRejection>(rejection);

        return new EndpointCheckAllowed();
    }
}
