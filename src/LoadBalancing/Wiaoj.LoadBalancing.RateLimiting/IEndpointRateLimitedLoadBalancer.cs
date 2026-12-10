using Wiaoj.Preconditions;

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
    private EndpointQuotaResult(EndpointQuotaOutcome outcome, ILoadBalancerLease<T>? lease, TimeSpan? retryAfter) {
        Outcome = outcome;
        Lease = lease;
        RetryAfter = retryAfter;
    }

    /// <summary>Creates a successful result that transfers the non-null lease to the caller.</summary>
    public static EndpointQuotaResult<T> Acquired(ILoadBalancerLease<T> lease) {
        Preca.ThrowIfNull(lease, static () => new ArgumentNullException(nameof(lease)));
        return new(EndpointQuotaOutcome.Acquired, lease, retryAfter: null);
    }

    /// <summary>Creates a rejection with no eligible endpoint and no retry advice. This is also the default result.</summary>
    public static EndpointQuotaResult<T> NoEligibleEndpoint() => default;

    /// <summary>Creates a quota rejection without retry advice.</summary>
    public static EndpointQuotaResult<T> QuotaDenied() =>
        new(EndpointQuotaOutcome.QuotaDenied, lease: null, retryAfter: null);

    /// <summary>Creates a quota rejection with strictly positive advisory delay.</summary>
    public static EndpointQuotaResult<T> QuotaDenied(TimeSpan retryAfter) {
        Preca.ThrowIfNegativeOrZero(retryAfter,
            static () => new ArgumentOutOfRangeException(nameof(retryAfter), "Retry advice must be positive."));
        return new(EndpointQuotaOutcome.QuotaDenied, lease: null, retryAfter: retryAfter);
    }

    public EndpointQuotaOutcome Outcome { get; }
    public ILoadBalancerLease<T>? Lease { get; }
    public TimeSpan? RetryAfter { get; }
}
