namespace Wiaoj.LoadBalancing.RateLimiting;

/// <summary>Selects a backend and spends one permit from its in-process quota.</summary>
public interface IEndpointRateLimitedLoadBalancer<T> {
    ValueTask<EndpointQuotaResult<T>> AcquireAsync(LoadBalancingContext context,
        CancellationToken cancellationToken = default);
}

public enum EndpointQuotaOutcome {
    NoEligibleEndpoint,
    Acquired,
    QuotaDenied
}

/// <summary>An acquisition outcome and optional advisory time until the earliest denied bucket may admit work.</summary>
/// <remarks>A successful result transfers ownership of the lease to its caller.</remarks>
public readonly struct EndpointQuotaResult<T> {
    internal EndpointQuotaResult(EndpointQuotaOutcome outcome, ILoadBalancerLease<T>? lease = null, TimeSpan? retryAfter = null) {
        Outcome = outcome;
        Lease = lease;
        RetryAfter = retryAfter;
    }

    public EndpointQuotaOutcome Outcome { get; }
    public ILoadBalancerLease<T>? Lease { get; }
    public TimeSpan? RetryAfter { get; }
}
