using Wiaoj.RateLimiting;

namespace Wiaoj.LoadBalancing.RateLimiting;

/// <summary>
/// Selects an endpoint under the logical and endpoint policies bound to a pool or endpoint.
/// </summary>
/// <remarks>
/// A logical refusal returns before selection. An endpoint refusal releases that candidate and
/// may select another one from the same bounded snapshot. A granted result transfers ownership
/// of the lease, including any concurrency permits acquired with it.
/// </remarks>
public interface ILoadBalancingRateLimited<TEndpoint> {
    /// <summary>Acquires with the logical key supplied explicitly.</summary>
    ValueTask<LoadBalancingRateLimitResult<TEndpoint>> AcquireAsync(
        string logicalKey, LoadBalancingContext context, CancellationToken cancellationToken = default);

    /// <summary>Acquires using <see cref="LoadBalancingContext.SessionKey"/> as the logical key.</summary>
    ValueTask<LoadBalancingRateLimitResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, CancellationToken cancellationToken = default);
}

/// <summary>Which stage produced a rate-limited acquisition result.</summary>
public enum LoadBalancingRateLimitOutcome {
    NoEligibleEndpoint,
    Acquired,
    LogicalDenied,
    WorkloadDenied,
    EndpointDenied
}

/// <summary>
/// The outcome of one rate-limited acquisition. A successful result owns its lease.
/// </summary>
public readonly struct LoadBalancingRateLimitResult<TEndpoint> {
    private LoadBalancingRateLimitResult(LoadBalancingRateLimitOutcome outcome, ILoadBalancerLease<TEndpoint>? lease,
        RateLimitRejection? logicalRejection, RateLimitRejection? workloadRejection,
        EndpointId deniedEndpointId, RateLimitRejection? endpointRejection) {
        Outcome = outcome;
        Lease = lease;
        LogicalRejection = logicalRejection;
        WorkloadRejection = workloadRejection;
        DeniedEndpointId = deniedEndpointId;
        EndpointRejection = endpointRejection;
    }

    /// <summary>The stage that produced this result.</summary>
    public LoadBalancingRateLimitOutcome Outcome { get; }

    /// <summary>The transferred lease when <see cref="Outcome"/> is Acquired; otherwise null.</summary>
    public ILoadBalancerLease<TEndpoint>? Lease { get; }

    /// <summary>The original logical refusal when <see cref="Outcome"/> is LogicalDenied.</summary>
    public RateLimitRejection? LogicalRejection { get; }

    /// <summary>The original workload refusal when <see cref="Outcome"/> is WorkloadDenied.</summary>
    public RateLimitRejection? WorkloadRejection { get; }

    /// <summary>The last endpoint refused in this acquisition, when any.</summary>
    public EndpointId DeniedEndpointId { get; }

    /// <summary>The original endpoint refusal reported for <see cref="DeniedEndpointId"/>.</summary>
    public RateLimitRejection? EndpointRejection { get; }

    internal static LoadBalancingRateLimitResult<TEndpoint> Acquired(ILoadBalancerLease<TEndpoint> lease) =>
        new(LoadBalancingRateLimitOutcome.Acquired, lease, null, null, default, null);

    internal static LoadBalancingRateLimitResult<TEndpoint> LogicalDenied(RateLimitRejection rejection) =>
        new(LoadBalancingRateLimitOutcome.LogicalDenied, null, rejection, null, default, null);

    internal static LoadBalancingRateLimitResult<TEndpoint> WorkloadDenied(RateLimitRejection rejection) =>
        new(LoadBalancingRateLimitOutcome.WorkloadDenied, null, null, rejection, default, null);

    internal static LoadBalancingRateLimitResult<TEndpoint> EndpointDenied(EndpointId endpointId, RateLimitRejection rejection) =>
        new(LoadBalancingRateLimitOutcome.EndpointDenied, null, null, null, endpointId, rejection);

    /// <summary>No candidate was eligible. This is also the default result.</summary>
    public static LoadBalancingRateLimitResult<TEndpoint> NoEligibleEndpoint() => default;
}
