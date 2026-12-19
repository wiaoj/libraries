using Wiaoj.Preconditions;
using Wiaoj.RateLimiting;

using Wiaoj.LoadBalancing.RateLimiting;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.LoadBalancing;
#pragma warning restore IDE0130

/// <summary>Opt-in logical quota applied once before endpoint selection.</summary>
public static class LogicalRateLimitExecutionExtensions {
    /// <summary>Acquires a named rate policy and, only if admitted, runs one non-owning operation.</summary>
    /// <remarks>
    /// The trusted caller supplies an endpoint-independent logical quota key. A committed debit is not refunded
    /// if endpoint admission later refuses or the caller stops waiting. StoreUnavailable remains a policy refusal.
    /// There is no endpoint quota or retry in this overload.
    /// </remarks>
    public static ValueTask<LogicalLoadBalancingResult<TResult, RateLimitRejection>> ExecuteWithNamedRateLimitAsync<TEndpoint, TResult>(
        this LoadBalancingExecutor<TEndpoint> executor, IRateLimiter limiter, string policyName, string quotaKey, int cost,
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, TimeSpan timeout,
        Func<TEndpoint, CancellationToken, ValueTask<LoadBalancingWorkResult<TResult>>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(executor);
        Preca.ThrowIfNull(limiter);
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(quotaKey);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);
        return executor.ExecuteOnceWithLogicalAdmissionAsync<TResult, RateLimitRejection>(
            context, attemptId, timeout, AdmitAsync, operation, cancellationToken);

        async ValueTask<LogicalAdmissionDecision<RateLimitRejection>> AdmitAsync(CancellationToken token) {
            var decision = await limiter.TryAcquireAsync(policyName, quotaKey, cost, token).ConfigureAwait(false);
            if(decision.TryGetValue(out RateLimitRejection rejection))
                return new LogicalAdmissionRejected<RateLimitRejection>(rejection);

            return new LogicalAdmissionAllowed();
        }
    }
}
