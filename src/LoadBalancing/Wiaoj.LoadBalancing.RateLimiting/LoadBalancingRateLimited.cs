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
        IDisposable? workloadPermit = null;
        bool logicalTransferred = false;
        bool workloadTransferred = false;
        try {
            // Workload admission runs before selection so a refused permit never reserves an endpoint.
            if(policies.Workload is { } workload) {
                QuotaAcquisition admission = await workload.AcquireAsync(provider, context, cancellationToken)
                    .ConfigureAwait(false);
                if(!admission.IsAllowed)
                    return LoadBalancingRateLimitResult<TEndpoint>.WorkloadDenied(admission.Rejection!.Value);
                workloadPermit = admission.Permit;
            }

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
                        workloadTransferred = true;
                        return LoadBalancingRateLimitResult<TEndpoint>.Acquired(
                            new RateLimitedLease<TEndpoint>(lease, logicalPermit, workloadPermit, endpointPermit));
                    }

                    QuotaAcquisition quota = await endpointPolicy
                        .AcquireEndpointAsync(provider, EndpointKey(endpointId), lease.Endpoint, endpointId, cancellationToken)
                        .ConfigureAwait(false);
                    // Own the permit before observing cancellation: the finally releases an untransferred one.
                    endpointPermit = quota.Permit;
                    cancellationToken.ThrowIfCancellationRequested();
                    if(quota.IsAllowed) {
                        leaseTransferred = true;
                        logicalTransferred = true;
                        workloadTransferred = true;
                        return LoadBalancingRateLimitResult<TEndpoint>.Acquired(
                            new RateLimitedLease<TEndpoint>(lease, logicalPermit, workloadPermit, endpointPermit));
                    }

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
            try {
                if(!logicalTransferred)
                    logicalPermit?.Dispose();
            } finally {
                if(!workloadTransferred)
                    workloadPermit?.Dispose();
            }
        }
    }

    private string EndpointKey(EndpointId endpointId) =>
        string.Create(CultureInfo.InvariantCulture, $"{policies.KeyPrefix}:{endpointId.Value.Length}:{endpointId.Value}");
}

/// <summary>
/// Transfers the endpoint lease together with every permit acquired for it. Disposing it
/// releases the endpoint lease first, then the endpoint, logical and workload permits.
/// A permit is released once even when disposal is repeated.
/// </summary>
internal sealed class RateLimitedLease<TEndpoint>(
    ILoadBalancerLease<TEndpoint> inner,
    IDisposable? logicalPermit,
    IDisposable? workloadPermit,
    IDisposable? endpointPermit) : ILoadBalancerLease<TEndpoint>, IEndpointObservation {
    private int _permitsReleased;

    public EndpointId EndpointId => inner.EndpointId;
    public TEndpoint Endpoint => inner.Endpoint;
    public IEndpointState<TEndpoint> State => inner.State;

    public TimeSpan Complete() {
        try {
            return inner.Complete();
        } finally {
            // The inner reservation may be released even when reporting its elapsed time throws.
            ReleasePermits();
        }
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
        try {
            endpointPermit?.Dispose();
        } finally {
            try {
                logicalPermit?.Dispose();
            } finally {
                workloadPermit?.Dispose();
            }
        }
    }
}
