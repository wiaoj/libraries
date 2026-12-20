using Wiaoj.Preconditions;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting.Internal;

internal sealed class PartitionedRateLimiter<TRequest>(string name, PartitionRule<TRequest, BucketSettings>[] rules, TimeProvider clock, string metricName)
    : IPartitionedRateLimiter<TRequest> where TRequest : notnull {
    private readonly string _root = PartitionKey.Root(name);
    private readonly BoundedTokenBuckets?[] _buckets = rules.Select(rule =>
        rule.Settings is null ? null : new BoundedTokenBuckets(metricName, rule.Settings, clock, RequestType<TRequest>.MetricName)).ToArray();

    public ValueTask<RateLimitDecision> TryAcquireAsync(TRequest request, int cost = 1, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();

        RateLimitDecision decision = Evaluate(request, cost, cancellationToken);
        RateLimitingMetrics.RecordDecision(metricName, "TokenBucket", decision, cost, RequestType<TRequest>.MetricName);
        return ValueTask.FromResult(decision);
    }

    private RateLimitDecision Evaluate(TRequest request, int cost, CancellationToken cancellationToken) {
        if(rules.Length == 1) {
            return this._buckets[0]!.Charge(this._root, cost, cancellationToken);
        }

        // The resolved keys are consumed inside this call and never retained, so the
        // bounded rule tree can use stack storage instead of a per-request array.
        if(rules.Length <= 8) {
            SmallPartitionKeyBuffer small = default;
            return Charge(small, request, cost, cancellationToken);
        }
        PartitionKeyBuffer storage = default;
        return Charge(storage, request, cost, cancellationToken);
    }

    private RateLimitDecision Charge(Span<string?> keys, TRequest request, int cost, CancellationToken cancellationToken) {
        PartitionKey.Resolve(this._root, rules, request, keys);
        cancellationToken.ThrowIfCancellationRequested();
        long remaining = long.MaxValue;
        for(int i = 0; i < rules.Length; i++) {
            if(keys[i] is not { } key || this._buckets[i] is not { } buckets) {
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            RateLimitDecision decision = buckets.Charge(key, cost, cancellationToken);
            if(!decision.IsAllowed) {
                return decision;
            }
            remaining = Math.Min(remaining, decision.Remaining!.Value);
        }
        return remaining == long.MaxValue ? RateLimitDecision.Allowed() : RateLimitDecision.Allowed(remaining);
    }

    public int PruneIdle() {
        int removed = 0;
        foreach(BoundedTokenBuckets? buckets in this._buckets) {
            removed += buckets?.PruneIdle() ?? 0;
        }
        return removed;
    }

    // Retained bucket identities per rule. Test/diagnostic surface only; no partition values are exposed.
    internal int RetainedEntryCountFor(int rule) {
        Preca.ThrowIf(rule < 0 || rule >= this._buckets.Length, static () => new ArgumentOutOfRangeException(nameof(rule)));
        return this._buckets[rule]?.Count ?? 0;
    }
    internal int RetainedEntryCount => this._buckets.Sum(buckets => buckets?.Count ?? 0);
}
