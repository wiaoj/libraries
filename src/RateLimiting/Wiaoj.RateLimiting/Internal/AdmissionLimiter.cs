using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting.Internal;

internal sealed record FailureSettings(StoreFailureBehavior Behavior, Predicate<Exception> IsStoreFailure);
internal sealed record WindowSettings(int Limit, TimeSpan Window, bool Sliding);
internal sealed record AdmissionSettings(ConcurrencySettings? Limit, string? Policy, BucketSettings? Bucket, WindowSettings? Window, FailureSettings? Failure);

internal sealed class AdmissionLimiter<TRequest> : IRequestLimiter<TRequest> where TRequest : notnull {
    private readonly string _name;
    private readonly string _root;
    private readonly PartitionRule<TRequest, AdmissionSettings>[] _rules;
    private readonly ConcurrencyReservations? _reservations;
    private static readonly ConcurrencyAcquisition TimeOnly = new(new NoopPermit());
    private sealed class NoopPermit : IConcurrencyPermit {
        public void Dispose() { }
    }
    private readonly Quota[] _quotas;

    internal AdmissionLimiter(string name, PartitionRule<TRequest, AdmissionSettings>[] rules, IServiceProvider provider, string counterName, string metricName) {
        var clock = provider.GetRequiredService<TimeProvider>();
        this._name = metricName;
        this._root = PartitionKey.Root(name);
        this._rules = rules;
        if(rules.Any(rule => rule.Settings!.Limit is not null))
            this._reservations = new(rules.Select(rule => rule.Settings!.Limit));
        List<Quota> quotas = [];
        for(int index = 0; index < rules.Length; index++) {
            var settings = rules[index].Settings!;
            if(settings.Policy is { } policy) {
                var algorithm = provider.GetRequiredService<IRateLimiter>().GetPolicy(policy);
                if(settings.Failure is not null && algorithm is not IStoreBackedRateLimitAlgorithm) {
                    throw new InvalidOperationException(
                        $"OnStoreFailure in request policy '{metricName}' at scope {index} requires '{policy}' to implement " +
                        $"{nameof(IStoreBackedRateLimitAlgorithm)}. Resolved {algorithm.GetType().Name}.");
                }
                quotas.Add(new(index, algorithm, null, CreateFallback(settings.Failure)));
            }
            else if(settings.Window is { } window) {
                var factory = provider.GetRequiredService<IDistributedCounterFactory>();
                IRateLimitAlgorithm algorithm = window.Sliding
                    ? new SlidingWindowRateLimiter(factory, metricName, counterName, RequestType<TRequest>.MetricName, window.Limit, window.Window, clock,
                        provider.GetService<ILogger<SlidingWindowRateLimiter>>() ?? NullLogger<SlidingWindowRateLimiter>.Instance)
                    : new FixedWindowRateLimiter(factory, metricName, counterName, RequestType<TRequest>.MetricName, window.Limit, window.Window,
                        provider.GetService<ILogger<FixedWindowRateLimiter>>() ?? NullLogger<FixedWindowRateLimiter>.Instance);
                quotas.Add(new(index, algorithm, null, CreateFallback(settings.Failure)));
            }
            else if(settings.Bucket is { } bucket) {
                quotas.Add(new(index, null, new BoundedTokenBuckets(metricName, bucket, clock, RequestType<TRequest>.MetricName), null));
            }
        }
        this._quotas = [.. quotas];
    }

    public async ValueTask<ConcurrencyAcquisition> TryAcquireAsync(TRequest request, int cost = 1,
        CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();

        // Evaluate each predicate and selector once. No user code or provider I/O runs under the reservation lock.
        string?[] keys = PartitionKey.Resolve(this._root, this._rules, request);
        var acquisition = this._reservations?.TryAcquire(keys, cancellationToken) ?? TimeOnly;
        if(acquisition is not IConcurrencyPermit permit) {
            return acquisition.TryGetValue(out RateLimitRejection refusal) && acquisition.RejectedScope is int index
                ? new ConcurrencyAcquisition(refusal, index, PartitionKey.Depth(this._rules, index))
                : acquisition;
        }

        bool transferred = false;
        try {
            foreach(var quota in this._quotas) {
                if(keys[quota.Index] is not { } key) continue;
                cancellationToken.ThrowIfCancellationRequested();
                RateLimitDecision decision;
                if(quota.Bucket is { } bucket) {
                    decision = bucket.Charge(key, cost);
                    RateLimitingMetrics.RecordDecision(this._name, "TokenBucket", decision, cost, RequestType<TRequest>.MetricName);
                }
                else {
                    decision = await ChargeNamedAsync(quota, key, cost, cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if(decision is RateLimitRejection rejection) return new ConcurrencyAcquisition(rejection, quota.Index, PartitionKey.Depth(this._rules, quota.Index));
            }
            cancellationToken.ThrowIfCancellationRequested();
            transferred = true;
            return acquisition;
        }
        finally {
            if(!transferred) permit.Dispose();
        }
    }

    private static ValueTask<RateLimitDecision> ChargeNamedAsync(Quota quota, string key, int cost, CancellationToken token) {
        // Conditions inherit the parent digest. Include the static rule index so siblings never share a debit.
        string scopedKey = $"ad1:{quota.Index:X2}:{key}";
        return quota.Fallback is not null
            ? ((IStoreBackedRateLimitAlgorithm)quota.Algorithm!).TryAcquireWithStoreFallbackAsync(scopedKey, cost, quota.Fallback, token)
            : quota.Algorithm!.TryAcquireAsync(scopedKey, cost, token);
    }

    private Func<Exception, RateLimitDecision?>? CreateFallback(FailureSettings? failure) {
        if(failure is null || failure.Behavior == StoreFailureBehavior.Propagate) return null;
        return error => {
            if(error is OperationCanceledException or OutOfMemoryException || !failure.IsStoreFailure(error)) return null;
            if(failure.Behavior == StoreFailureBehavior.FailClosed) {
                RateLimitingMetrics.RecordStoreRejection(this._name, "classified_failure", RequestType<TRequest>.MetricName);
                return RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable);
            }
            RateLimitingMetrics.RecordStoreFallback(this._name, "classified_failure", RequestType<TRequest>.MetricName);
            return RateLimitDecision.Allowed();
        };
    }

    public int PruneIdle() {
        int removed = 0;
        foreach(var quota in this._quotas) removed += quota.Bucket?.PruneIdle() ?? 0;
        return removed;
    }

    private sealed record Quota(int Index, IRateLimitAlgorithm? Algorithm, BoundedTokenBuckets? Bucket, Func<Exception, RateLimitDecision?>? Fallback);
}
