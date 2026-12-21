using Wiaoj.RateLimiting;

namespace Wiaoj.LoadBalancing.RateLimiting;

/// <summary>
/// Selects an endpoint under the logical, workload and endpoint policies bound to a pool or endpoint.
/// </summary>
/// <remarks>
/// A logical or workload refusal returns before selection. An endpoint refusal releases that
/// candidate and may select another one from the same bounded snapshot. A granted result transfers
/// ownership of the lease, including every concurrency permit acquired with it. Time-quota debits
/// already made are not refunded.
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
    NoEligibleEndpoint = 0,
    Acquired = 1,
    LogicalDenied = 2,
    // Appended so the existing EndpointDenied ordinal stays stable.
    EndpointDenied = 3,
    WorkloadDenied = 4
}

/// <summary>
/// The outcome of one rate-limited acquisition. A successful result owns its lease.
/// </summary>
public readonly struct LoadBalancingRateLimitResult<TEndpoint> {
    // One admission rejection field serves both pre-selection slots, so adding workload
    // denial does not grow this public struct.
    private readonly RateLimitRejection? _admissionRejection;

    private LoadBalancingRateLimitResult(LoadBalancingRateLimitOutcome outcome, ILoadBalancerLease<TEndpoint>? lease,
        RateLimitRejection? admissionRejection, EndpointId deniedEndpointId, RateLimitRejection? endpointRejection) {
        Outcome = outcome;
        Lease = lease;
        _admissionRejection = admissionRejection;
        DeniedEndpointId = deniedEndpointId;
        EndpointRejection = endpointRejection;
    }

    /// <summary>The stage that produced this result.</summary>
    public LoadBalancingRateLimitOutcome Outcome { get; }

    /// <summary>The transferred lease when <see cref="Outcome"/> is Acquired; otherwise null.</summary>
    public ILoadBalancerLease<TEndpoint>? Lease { get; }

    /// <summary>The original logical refusal when <see cref="Outcome"/> is LogicalDenied.</summary>
    public RateLimitRejection? LogicalRejection =>
        Outcome is LoadBalancingRateLimitOutcome.LogicalDenied ? _admissionRejection : null;

    /// <summary>The original workload refusal when <see cref="Outcome"/> is WorkloadDenied.</summary>
    public RateLimitRejection? WorkloadRejection =>
        Outcome is LoadBalancingRateLimitOutcome.WorkloadDenied ? _admissionRejection : null;

    /// <summary>The last endpoint refused in this acquisition, when any.</summary>
    public EndpointId DeniedEndpointId { get; }

    /// <summary>The original endpoint refusal reported for <see cref="DeniedEndpointId"/>.</summary>
    public RateLimitRejection? EndpointRejection { get; }

    internal static LoadBalancingRateLimitResult<TEndpoint> Acquired(ILoadBalancerLease<TEndpoint> lease) =>
        new(LoadBalancingRateLimitOutcome.Acquired, lease, null, default, null);

    internal static LoadBalancingRateLimitResult<TEndpoint> LogicalDenied(RateLimitRejection rejection) =>
        new(LoadBalancingRateLimitOutcome.LogicalDenied, null, rejection, default, null);

    internal static LoadBalancingRateLimitResult<TEndpoint> WorkloadDenied(RateLimitRejection rejection) =>
        new(LoadBalancingRateLimitOutcome.WorkloadDenied, null, rejection, default, null);

    internal static LoadBalancingRateLimitResult<TEndpoint> EndpointDenied(EndpointId endpointId, RateLimitRejection rejection) =>
        new(LoadBalancingRateLimitOutcome.EndpointDenied, null, null, endpointId, rejection);

    /// <summary>No candidate was eligible. This is also the default result.</summary>
    public static LoadBalancingRateLimitResult<TEndpoint> NoEligibleEndpoint() => default;
}
