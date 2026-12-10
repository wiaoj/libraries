using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Runtime.CompilerServices;
using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;
using Wiaoj.RateLimiting;

namespace Wiaoj.LoadBalancing.RateLimiting;

/// <summary>Applies an isolated token bucket to each live backend registration in a selector.</summary>
internal sealed class EndpointRateLimitedLoadBalancer<T> : IEndpointRateLimitedLoadBalancer<T> {
    private readonly LoadBalancer<T> _selector;
    private readonly ILogger _logger;
    private readonly ConditionalWeakTable<object, Bucket> _buckets = new();
    private readonly ConditionalWeakTable<object, Bucket>.CreateValueCallback _createBucket;

    public EndpointRateLimitedLoadBalancer(LoadBalancer<T> selector, int capacity, TimeSpan refillWindow)
        : this(selector, capacity, refillWindow, TimeProvider.System) {
    }

    internal EndpointRateLimitedLoadBalancer(LoadBalancer<T> selector, int capacity, TimeSpan refillWindow,
        TimeProvider clock)
        : this(selector, capacity, refillWindow, clock, NullLogger.Instance) { }

    internal EndpointRateLimitedLoadBalancer(LoadBalancer<T> selector, int capacity, TimeSpan refillWindow,
        TimeProvider clock, ILogger logger) {
        Preca.ThrowIfNull(selector);
        Preca.ThrowIfNull(logger);
        ValidateOptions(capacity, refillWindow);
        _selector = selector;
        _logger = logger;
        _createBucket = _ => new Bucket(new TokenBucketRateLimiter(capacity, refillWindow, clock));
    }

    internal static void ValidateOptions(int capacity, TimeSpan refillWindow) {
        Preca.ThrowIfLessThan(capacity, 1, nameof(capacity));
        Preca.ThrowIfLessThanOrEqualTo(refillWindow.Ticks, 0L, nameof(refillWindow));
    }

    public async ValueTask<EndpointQuotaResult<T>> AcquireAsync(LoadBalancingContext context,
        CancellationToken cancellationToken = default) {
        var activity = LoadBalancingInstrumentation.StartQuota();
        string outcome = "Faulted";
        int selectionAttempts = 0, quotaDenials = 0;
        TimeSpan? retryAdvice = null;
        try {
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = _selector.CaptureSelectionSnapshot();
            HashSet<EndpointId>? denied = null;
            TimeSpan? earliestRetry = null;
            bool allDenialsOfferAdvice = true;

            // The snapshot fixes the maximum work and prevents chasing replacements.
            // Eligibility is checked afresh before reserving every distinct candidate.
            for(int attempt = 0; attempt < snapshot.Count; attempt++) {
                cancellationToken.ThrowIfCancellationRequested();
                selectionAttempts++;
                if(!_selector.TryAcquireFromSnapshot(in context, snapshot, denied, out var lease, out var decision)) {
                    if(decision.Reason is not LoadBalancingDecisionReason.NoEligibleBackends) {
                        outcome = "NoEligibleEndpoint";
                        return EndpointQuotaResult<T>.NoEligibleEndpoint();
                    }
                    break;
                }

                bool transferred = false;
                try {
                    var reservation = (LoadBalancerLease<T>)lease;
                    Bucket bucket = _buckets.GetValue(reservation.RegistrationIdentity, _createBucket);
                    RateLimitDecision quota = await bucket.Limiter.TryAcquireAsync(bucket.Key, 1, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if(quota.IsAllowed) {
                        transferred = true;
                        outcome = "Acquired";
                        return EndpointQuotaResult<T>.Acquired(lease);
                    }

                    quotaDenials++;
                    (denied ??= []).Add(lease.EndpointId);
                    if(quota.RetryAfter is { } retry && retry > TimeSpan.Zero) {
                        if(earliestRetry is null || retry < earliestRetry)
                            earliestRetry = retry;
                    } else {
                        allDenialsOfferAdvice = false;
                    }
                } finally {
                    if(!transferred)
                        lease.Dispose();
                }
            }

            if(denied is null) {
                outcome = "NoEligibleEndpoint";
                return EndpointQuotaResult<T>.NoEligibleEndpoint();
            }

            outcome = "QuotaDenied";
            if(allDenialsOfferAdvice && earliestRetry is { } retryAfter) {
                retryAdvice = retryAfter;
                return EndpointQuotaResult<T>.QuotaDenied(retryAfter);
            }
            return EndpointQuotaResult<T>.QuotaDenied();
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            outcome = "Canceled";
            throw;
        } finally {
            LoadBalancingInstrumentation.ReportQuota(_logger, activity, outcome, selectionAttempts, quotaDenials, retryAdvice);
            LoadBalancingInstrumentation.Stop(activity);
        }
    }

    private sealed class Bucket(TokenBucketRateLimiter limiter) {
        internal TokenBucketRateLimiter Limiter { get; } = limiter;
        // Never forward a backend URI, endpoint ID, request key or tenant to the limiter.
        internal string Key { get; } = Guid.NewGuid().ToString("N");
    }
}
