using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Explicit async selector for a pool that requires an external capacity authority.</summary>
/// <remarks>
/// The caller supplies an authority usable for the selector's lifetime. The pool is never locked during a
/// provider call. Every pending call owns a provisional local lease. A provider that ignores cancellation
/// delays completion; a late grant is released rather than handed to canceled work.
/// </remarks>
public sealed class AsyncLoadBalancer<TEndpoint> : IAsyncLoadBalancer<TEndpoint> {
    private readonly EndpointPool<TEndpoint> _pool;
    private readonly ILoadBalancingPolicy<TEndpoint> _policy;
    private readonly LoadBalancingPoolId _poolId;
    private readonly ILoadBalancingCapacityProvider _capacity;
    private readonly LoadBalancerOptions<TEndpoint> _options;

    public AsyncLoadBalancer(EndpointPool<TEndpoint> pool, ILoadBalancingPolicy<TEndpoint> policy,
        LoadBalancingPoolId poolId, ILoadBalancingCapacityProvider capacity, LoadBalancerOptions<TEndpoint>? options = null) {
        Preca.ThrowIfNull(pool);
        Preca.ThrowIfNull(policy);
        Preca.ThrowIfNull(poolId);
        Preca.ThrowIfNull(capacity);
        Preca.ThrowIf(!pool.RequiresExternalCapacity,
            static () => new ArgumentException("The pool must require external capacity to prevent synchronous bypass.", nameof(pool)));
        _pool = pool;
        _policy = policy;
        _poolId = poolId;
        _capacity = capacity;
        _options = options ?? LoadBalancerOptions<TEndpoint>.Default;
    }

    public async ValueTask<LoadBalancingAdmissionResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(attemptId);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = _pool.Endpoints;
        var ticket = new PendingCapacityAdmission<TEndpoint>();
        HashSet<EndpointId>? providerDenied = null;
        for(int remaining = snapshot.Count; remaining > 0; remaining--) {
            cancellationToken.ThrowIfCancellationRequested();
            if(!_pool.Decide(_policy, _options, in context, preview: false, out var local, out var decision,
                snapshot, providerDenied, ticket)) {
                cancellationToken.ThrowIfCancellationRequested();
                if(decision.Reason == LoadBalancingDecisionReason.SelectionBecameUnavailable)
                    return LoadBalancingAdmissionResult<TEndpoint>.Unavailable;
                return providerDenied is not null || decision.Saturated > 0 ||
                    decision.Reason == LoadBalancingDecisionReason.PoolSaturated
                    ? LoadBalancingAdmissionResult<TEndpoint>.Busy
                    : LoadBalancingAdmissionResult<TEndpoint>.NoEligibleEndpoint;
            }

            IAsyncDisposable? external = null;
            try {
                cancellationToken.ThrowIfCancellationRequested();
                var outcome = await _capacity.ReserveAsync(new(_poolId, local.EndpointId, attemptId), cancellationToken)
                    .ConfigureAwait(false);
                external = outcome.Reservation;
                cancellationToken.ThrowIfCancellationRequested();
                if(external is not null) {
                    bool current = _pool.IsPendingAdmissionCurrent(ticket);
                    cancellationToken.ThrowIfCancellationRequested();
                    if(!current)
                        return LoadBalancingAdmissionResult<TEndpoint>.Unavailable;
                    var granted = new LoadBalancingAdmissionResult<TEndpoint>.Granted(new JointCapacityLease<TEndpoint>(local, external));
                    // Ownership of both leases is transferred as one handoff.
                    local = null;
                    external = null;
                    return granted;
                }

                if(outcome.Status != LoadBalancingCapacityStatus.Busy)
                    return LoadBalancingAdmissionResult<TEndpoint>.Unavailable;
                if(outcome.BusyScope != LoadBalancingCapacityBusyScope.Endpoint)
                    return LoadBalancingAdmissionResult<TEndpoint>.Busy;
                (providerDenied ??= []).Add(local.EndpointId);
            } finally {
                if(local is not null)
                    await ReleaseUntransferredAsync(local, external).ConfigureAwait(false);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return providerDenied is not null
            ? LoadBalancingAdmissionResult<TEndpoint>.Busy
            : LoadBalancingAdmissionResult<TEndpoint>.NoEligibleEndpoint;
    }

    private async ValueTask ReleaseUntransferredAsync(ILoadBalancerLease<TEndpoint> local, IAsyncDisposable? external) {
        bool externalFailed = false;
        try {
            if(external is not null)
                await external.DisposeAsync().ConfigureAwait(false);
        } catch(Exception) {
            // Preserve the rejected admission's primary outcome or exception.
            externalFailed = true;
        } finally {
            local.Dispose();
        }
        if(externalFailed)
            _pool.ReportUntransferredCapacityReleaseFailure();
    }
}
