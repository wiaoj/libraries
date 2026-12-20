using System.Collections.Immutable;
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

/// <summary>One composed result: execution, logical rejection without selection, or endpoint rejection after capacity.</summary>
public readonly union NamedQuotaExecutionResult<TResult>(
    LoadBalancingExecutionResult<TResult>, LogicalAdmissionRejected<RateLimitRejection>, EndpointRateLimitRejected);

/// <summary>Runs one attempt with a dedicated named endpoint quota and a configured async selector.</summary>
public sealed class NamedEndpointRateLimitedExecutor<TEndpoint> {
    private readonly LoadBalancingExecutor<TEndpoint> _executor;
    private readonly IRateLimiter _limiter;
    private readonly string _policyName;
    private readonly string _poolKeyPrefix;
    private readonly TimeProvider _clock;

    /// <summary>Binds a selector and a policy dedicated to endpoint quota; the selector owns its persistent pool ID.</summary>
    public NamedEndpointRateLimitedExecutor(AsyncLoadBalancer<TEndpoint> selector, IRateLimiter limiter,
        string policyName, TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(selector);
        Preca.ThrowIfNull(limiter);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        _executor = new(selector, timeProvider);
        _clock = timeProvider ?? TimeProvider.System;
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

    /// <summary>Charges a logical quota before the existing endpoint-only flow under one deadline.</summary>
    /// <remarks>
    /// The endpoint policy must be dedicated and distinct from the logical policy. The application supplies a
    /// trusted endpoint-independent logical key. Confirmed debits are not refunded. The endpoint charge remains
    /// one unit; <paramref name="logicalCost"/> applies only to the logical quota. No retry or reselection.
    /// </remarks>
    public ValueTask<NamedQuotaExecutionResult<TResult>> ExecuteWithLogicalQuotaAsync<TResult>(
        string logicalPolicyName, string logicalKey, int logicalCost,
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalPolicyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(logicalCost);
        if(StringComparer.Ordinal.Equals(logicalPolicyName, _policyName))
            throw new ArgumentException("Logical and endpoint quota must use distinct named policies.", nameof(logicalPolicyName));

        return _executor.ExecuteOnceWithEndpointCheckAsync<TResult, RateLimitRejection, NamedQuotaExecutionResult<TResult>>(
            context, attemptId, timeout, CheckAsync, operation, static result => result,
            static (endpoint, rejection) => new EndpointRateLimitRejected(endpoint, rejection), cancellationToken,
            new(token => CheckLogicalAsync(logicalPolicyName, logicalKey, logicalCost, token),
                static rejection => new LogicalAdmissionRejected<RateLimitRejection>(rejection)));
    }

    /// <summary>Charges one logical quota, then runs retry-safe physical attempts with a dedicated endpoint quota.</summary>
    /// <remarks>
    /// The logical policy is evaluated once for the whole operation, even when the retry policy dispatches more than
    /// one attempt. Every attempt acquires and releases its own authoritative lease and charges its own endpoint
    /// bucket. The endpoint policy must be dedicated and distinct from the logical policy. Confirmed debits are not
    /// refunded. Only non-owning result values are used, and provider resources must stay alive until work settles.
    /// </remarks>
    public async ValueTask<NamedQuotaExecutionResult<TResult>> ExecuteWithLogicalQuotaAsync<TResult>(
        string logicalPolicyName, string logicalKey, int logicalCost,
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        LoadBalancingRetryPolicy<TResult> retryPolicy,
        CancellationToken cancellationToken = default) {
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalPolicyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(logicalKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(logicalCost);
        Preca.ThrowIfNull(retryPolicy);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.FromMilliseconds(1));
        if(StringComparer.Ordinal.Equals(logicalPolicyName, _policyName))
            throw new ArgumentException("Logical and endpoint quota must use distinct named policies.", nameof(logicalPolicyName));

        long started = _clock.GetTimestamp();
        ImmutableHashSet<EndpointId>? excluded = context.Excluded;
        EndpointId lastEndpoint = default;
        LoadBalancingWorkResult<TResult>? lastWork = null;

        async ValueTask<EndpointCheckDecision<RateLimitRejection>> CaptureCheckAsync(EndpointId id, CancellationToken token) {
            lastEndpoint = id;
            return await CheckAsync(id, token).ConfigureAwait(false);
        }

        async ValueTask<LoadBalancingWorkResult<TResult>> CaptureWorkAsync(TEndpoint endpoint, CancellationToken token) {
            LoadBalancingWorkResult<TResult> work = await operation(endpoint, token).ConfigureAwait(false);
            lastWork = work;
            return work;
        }

        for(int attempt = 1; ; attempt++) {
            cancellationToken.ThrowIfCancellationRequested();
            TimeSpan remaining = timeout - _clock.GetElapsedTime(started);
            // A positive sub-millisecond remainder is rejected by the executor's deadline validation.
            if(remaining < TimeSpan.FromMilliseconds(1))
                return LoadBalancingExecutionResult<TResult>.DeadlineExceeded;

            LoadBalancingContext attemptContext = attempt == 1 ? context : context with { Excluded = excluded };
            LoadBalancingAttemptId currentAttempt = attempt == 1 ? attemptId : new($"{attemptId.Value}#{attempt}");
            lastEndpoint = default;
            lastWork = null;
            LogicalExecutionCheck<RateLimitRejection, NamedQuotaExecutionResult<TResult>>? logical = attempt == 1
                ? new(token => CheckLogicalAsync(logicalPolicyName, logicalKey, logicalCost, token),
                    static rejection => new LogicalAdmissionRejected<RateLimitRejection>(rejection))
                : null;

            NamedQuotaExecutionResult<TResult> result =
                await _executor.ExecuteOnceWithEndpointCheckAsync<TResult, RateLimitRejection, NamedQuotaExecutionResult<TResult>>(
                    attemptContext, currentAttempt, remaining, CaptureCheckAsync, CaptureWorkAsync, static result => result,
                    static (endpoint, rejection) => new EndpointRateLimitRejected(endpoint, rejection), cancellationToken,
                    logical).ConfigureAwait(false);

            if(result is EndpointRateLimitRejected or LogicalAdmissionRejected<RateLimitRejection>)
                return result;
            if(result is not LoadBalancingExecutionResult<TResult> execution)
                throw new InvalidOperationException("The endpoint check returned an unexpected outcome.");
            if(execution.Status is not LoadBalancingExecutionStatus.Completed)
                return execution;
            if(lastWork is not { } work || !retryPolicy.ShouldRetry(work, attempt))
                return execution;

            excluded = (excluded ?? ImmutableHashSet<EndpointId>.Empty).Add(lastEndpoint);
            if(retryPolicy.Delay > TimeSpan.Zero) {
                TimeSpan left = timeout - _clock.GetElapsedTime(started);
                if(left < TimeSpan.FromMilliseconds(1))
                    return LoadBalancingExecutionResult<TResult>.DeadlineExceeded;

                // The backoff is part of the operation budget, not an unbounded wait after it.
                if(retryPolicy.Delay >= left) {
                    await Task.Delay(left, _clock, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    return LoadBalancingExecutionResult<TResult>.DeadlineExceeded;
                }
                await Task.Delay(retryPolicy.Delay, _clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async ValueTask<LogicalAdmissionDecision<RateLimitRejection>> CheckLogicalAsync(
        string policyName, string key, int cost, CancellationToken token) {
        var result = await _limiter.TryAcquireAsync(policyName, key, cost, token).ConfigureAwait(false);
        if(result.TryGetValue(out RateLimitRejection rejection))
            return new LogicalAdmissionRejected<RateLimitRejection>(rejection);
        return new LogicalAdmissionAllowed();
    }

    private async ValueTask<EndpointCheckDecision<RateLimitRejection>> CheckAsync(EndpointId id, CancellationToken token) {
        // This prefix already contains the exact length of the trusted pool identity; the remainder is the endpoint.
        var decision = await _limiter.TryAcquireAsync(_policyName, _poolKeyPrefix + id.Value, 1, token).ConfigureAwait(false);
        if(decision.TryGetValue(out RateLimitRejection rejection))
            return new EndpointCheckRejected<RateLimitRejection>(rejection);

        return new EndpointCheckAllowed();
    }
}
