using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;
using static Wiaoj.RateLimiting.TokenBucketRateLimiter;

namespace Wiaoj.RateLimiting.Internal;

internal sealed record BucketSettings(int Capacity, TimeSpan Window, int MaxKeys);

// All buckets in a scope have the same window. Last successful charge order is also safe expiry order.
internal sealed class BoundedTokenBuckets(string policy, BucketSettings settings, TimeProvider clock) {
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _buckets = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _expiry = [];
    private readonly double _refillPerSecond = settings.Capacity / settings.Window.TotalSeconds;

    internal RateLimitDecision Charge(string key, int cost) {
        RateLimitDecision decision;
        bool saturated;
        int removed;
        lock(this._gate) {
            MonotonicTimestamp now = clock.GetMonotonicTimestamp();
            removed = Prune(now, 1);
            decision = ChargeUnderLock(key, cost, now, out saturated);
        }
        RateLimitingMetrics.RecordDecision(policy, "TokenBucket", decision.IsAllowed, cost);
        RateLimitingMetrics.RecordPartitions(removed, saturated);
        return decision;
    }

    private RateLimitDecision ChargeUnderLock(string key, int cost, MonotonicTimestamp now, out bool saturated) {
        saturated = false;
        if(cost > settings.Capacity) {
            return RateLimitDecision.Denied(settings.Window, settings.Capacity);
        }

        this._buckets.TryGetValue(key, out LinkedListNode<Entry>? node);
        if(node is null && this._buckets.Count >= settings.MaxKeys) {
            saturated = true;
            TimeSpan idle = now - this._expiry.First!.Value.State.LastRefill;
            return RateLimitDecision.Denied(settings.Window - idle);
        }

        var result = TokenBucketRateLimiter.Charge(node?.Value.State, cost, settings.Capacity, this._refillPerSecond, now);
        if(!result.Update) {
            return result.Decision;
        }

        if(node is null) {
            this._buckets.Add(key, this._expiry.AddLast(new Entry(key, result.Next)));
        }
        else {
            this._expiry.Remove(node);
            node.Value = new(key, result.Next);
            this._expiry.AddLast(node);
        }
        return result.Decision;
    }

    internal int PruneIdle() {
        int removed;
        lock(this._gate) {
            removed = Prune(clock.GetMonotonicTimestamp(), int.MaxValue);
        }
        RateLimitingMetrics.RecordPartitions(removed, false);
        return removed;
    }

    private int Prune(MonotonicTimestamp now, int budget) {
        int removed = 0;
        while(removed < budget && this._expiry.First is { } first && now - first.Value.State.LastRefill >= settings.Window) {
            this._expiry.RemoveFirst();
            this._buckets.Remove(first.Value.Key);
            removed++;
        }
        return removed;
    }

    private readonly record struct Entry(string Key, BucketState State);
}
