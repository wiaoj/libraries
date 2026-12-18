using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting.Internal;

internal sealed record FailureSettings(StoreFailureBehavior Behavior, Predicate<Exception> IsStoreFailure);
internal sealed record AdmissionSettings(ConcurrencySettings? Limit, string? Policy, BucketSettings? Bucket, FailureSettings? Failure);

internal sealed class AdmissionLimiter<TRequest> : IAdmissionLimiter<TRequest> where TRequest : notnull {
    private readonly string _name;
    private readonly string _root;
    private readonly PartitionRule<TRequest, AdmissionSettings>[] _rules;
    private readonly ConcurrencyReservations _reservations;
    private readonly Quota[] _quotas;

    internal AdmissionLimiter(string name, PartitionRule<TRequest, AdmissionSettings>[] rules, IRateLimiter limiter, TimeProvider clock) {
        this._name = name;
        this._root = PartitionKey.Root(name);
        this._rules = rules;
        this._reservations = new(rules.Select(rule => rule.Settings!.Limit));
        List<Quota> quotas = [];
        for(int index = 0; index < rules.Length; index++) {
            var settings = rules[index].Settings!;
            if(settings.Policy is { } policy) {
                quotas.Add(new(index, limiter.GetPolicy(policy), null, CreateFallback(settings.Failure)));
            }
            else if(settings.Bucket is { } bucket) {
                quotas.Add(new(index, null, new BoundedTokenBuckets(name, bucket, clock), null));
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
        var acquisition = this._reservations.TryAcquire(keys, cancellationToken);
        if(acquisition is not IConcurrencyPermit permit) return acquisition;

        bool transferred = false;
        try {
            foreach(var quota in this._quotas) {
                if(keys[quota.Index] is not { } key) continue;
                cancellationToken.ThrowIfCancellationRequested();
                RateLimitDecision decision;
                if(quota.Bucket is { } bucket) {
                    decision = bucket.Charge(key, cost);
                    RateLimitingMetrics.RecordDecision(this._name, "TokenBucket", decision, cost);
                }
                else {
                    decision = await ChargeNamedAsync(quota, key, cost, cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if(decision is RateLimitRejection rejection) return new ConcurrencyAcquisition(rejection, quota.Index);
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
        return quota.Fallback is not null && quota.Algorithm is IStoreBackedRateLimitAlgorithm store
            ? store.TryAcquireWithStoreFallbackAsync(scopedKey, cost, quota.Fallback, token)
            : quota.Algorithm!.TryAcquireAsync(scopedKey, cost, token);
    }

    private Func<Exception, RateLimitDecision?>? CreateFallback(FailureSettings? failure) {
        if(failure is null || failure.Behavior == StoreFailureBehavior.Propagate) return null;
        return error => {
            if(error is OperationCanceledException or OutOfMemoryException || !failure.IsStoreFailure(error)) return null;
            if(failure.Behavior == StoreFailureBehavior.FailClosed)
                return RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable);
            RateLimitingMetrics.RecordStoreFallback(this._name, "classified_failure");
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
