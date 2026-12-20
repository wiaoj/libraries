using System.Globalization;
using Wiaoj.LoadBalancing.DependencyInjection;
using Wiaoj.RateLimiting;

namespace Wiaoj.LoadBalancing.RateLimiting;

internal sealed class LoadBalancingRateLimited<TEndpoint>(
    LoadBalancer<TEndpoint> selector,
    LoadBalancingRateLimitingRegistration<TEndpoint> policies,
    IServiceProvider provider) : ILoadBalancingRateLimited<TEndpoint> {
    public ValueTask<LoadBalancingRateLimitResult<TEndpoint>> AcquireAsync(
        LoadBalancingContext context, CancellationToken cancellationToken = default) =>
        AcquireAsync(context.SessionKey, context, cancellationToken);

    public async ValueTask<LoadBalancingRateLimitResult<TEndpoint>> AcquireAsync(
        string? logicalKey, LoadBalancingContext context, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        IDisposable? logicalPermit = null;
        bool logicalTransferred = false;
        try {
            if(policies.Logical is { } logical) {
                QuotaAcquisition admission = await logical
                    .AcquireLogicalAsync(provider, logicalKey ?? context.SessionKey, context, cancellationToken)
                    .ConfigureAwait(false);
                if(!admission.IsAllowed)
                    return LoadBalancingRateLimitResult<TEndpoint>.LogicalDenied(admission.Rejection!.Value);
                logicalPermit = admission.Permit;
            }

            var snapshot = selector.CaptureSelectionSnapshot();
            HashSet<EndpointId>? denied = null;
            bool anyEndpointDenied = false;
            EndpointId lastDenied = default;
            RateLimitRejection lastRejection = default;

            // The snapshot bounds reselection. A candidate is checked afresh before it is reserved.
            for(int attempt = 0; attempt < snapshot.Count; attempt++) {
                cancellationToken.ThrowIfCancellationRequested();
                if(!selector.TryAcquireFromSnapshot(in context, snapshot, denied, out var lease, out var decision)) {
                    if(decision.Reason is not LoadBalancingDecisionReason.NoEligibleBackends)
                        return LoadBalancingRateLimitResult<TEndpoint>.NoEligibleEndpoint();
                    break;
                }

                bool leaseTransferred = false;
                IDisposable? endpointPermit = null;
                try {
                    EndpointId endpointId = lease.EndpointId;
                    if(policies.ForEndpoint(endpointId) is not { } endpointPolicy) {
                        leaseTransferred = true;
                        logicalTransferred = true;
                        return LoadBalancingRateLimitResult<TEndpoint>.Acquired(
                            new RateLimitedLease<TEndpoint>(lease, logicalPermit, endpointPermit));
                    }

                    QuotaAcquisition quota = await endpointPolicy
                        .AcquireEndpointAsync(provider, EndpointKey(endpointId), lease.Endpoint, endpointId, cancellationToken)
                        .ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if(quota.IsAllowed) {
                        endpointPermit = quota.Permit;
                        leaseTransferred = true;
                        logicalTransferred = true;
                        return LoadBalancingRateLimitResult<TEndpoint>.Acquired(
                            new RateLimitedLease<TEndpoint>(lease, logicalPermit, endpointPermit));
                    }

                    endpointPermit = quota.Permit;
                    anyEndpointDenied = true;
                    lastDenied = endpointId;
                    lastRejection = quota.Rejection!.Value;
                    (denied ??= []).Add(endpointId);
                } finally {
                    if(!leaseTransferred) {
                        endpointPermit?.Dispose();
                        lease.Dispose();
                    }
                }
            }

            return anyEndpointDenied
                ? LoadBalancingRateLimitResult<TEndpoint>.EndpointDenied(lastDenied, lastRejection)
                : LoadBalancingRateLimitResult<TEndpoint>.NoEligibleEndpoint();
        } finally {
            if(!logicalTransferred)
                logicalPermit?.Dispose();
        }
    }

    private string EndpointKey(EndpointId endpointId) =>
        string.Create(CultureInfo.InvariantCulture, $"{policies.KeyPrefix}:{endpointId.Value.Length}:{endpointId.Value}");
}

/// <summary>
/// Transfers the endpoint lease together with any permits acquired for it. Disposing it
/// releases the endpoint lease first, then the endpoint and logical permits.
/// </summary>
internal sealed class RateLimitedLease<TEndpoint>(
    ILoadBalancerLease<TEndpoint> inner,
    IDisposable? logicalPermit,
    IDisposable? endpointPermit) : ILoadBalancerLease<TEndpoint>, IEndpointObservation {
    private int _permitsReleased;

    public EndpointId EndpointId => inner.EndpointId;
    public TEndpoint Endpoint => inner.Endpoint;
    public IEndpointState<TEndpoint> State => inner.State;

    public TimeSpan Complete() {
        TimeSpan elapsed = inner.Complete();
        ReleasePermits();
        return elapsed;
    }

    public void Dispose() {
        try {
            inner.Dispose();
        } finally {
            ReleasePermits();
        }
    }

    public bool TryRecord(EndpointObservation outcome) =>
        inner is IEndpointObservation observation && observation.TryRecord(outcome);

    private void ReleasePermits() {
        if(Interlocked.Exchange(ref _permitsReleased, 1) != 0)
            return;
        endpointPermit?.Dispose();
        logicalPermit?.Dispose();
    }
}
