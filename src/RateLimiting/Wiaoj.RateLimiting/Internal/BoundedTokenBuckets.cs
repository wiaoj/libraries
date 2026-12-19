using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;
using static Wiaoj.RateLimiting.TokenBucketRateLimiter;

namespace Wiaoj.RateLimiting.Internal;

internal sealed record BucketSettings(int Capacity, TimeSpan Window, int MaxKeys);

// All buckets in a scope have the same window. Last successful charge order is also safe expiry order.
internal sealed class BoundedTokenBuckets(string policy, BucketSettings settings, TimeProvider clock, string? requestType = null) {
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _buckets = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _expiry = [];
    private readonly double _refillPerSecond = settings.Capacity / settings.Window.TotalSeconds;

    internal RateLimitDecision Charge(string key, int cost, CancellationToken cancellationToken = default) {
        RateLimitDecision decision;
        bool saturated;
        int removed;
        lock(this._gate) {
            cancellationToken.ThrowIfCancellationRequested();
            MonotonicTimestamp now = clock.GetMonotonicTimestamp();
            cancellationToken.ThrowIfCancellationRequested();
            removed = Prune(now, 1);
            decision = ChargeUnderLock(key, cost, now, out saturated);
        }
        RateLimitingMetrics.RecordPartitions(policy, removed, saturated, requestType);
        return decision;
    }

    private RateLimitDecision ChargeUnderLock(string key, int cost, MonotonicTimestamp now, out bool saturated) {
        saturated = false;
        this._buckets.TryGetValue(key, out LinkedListNode<Entry>? node);
        var result = TokenBucketRateLimiter.Charge(node?.Value.State, cost, settings.Capacity, this._refillPerSecond, settings.Window, now);
        if(!result.Update) {
            return result.Decision;
        }

        if(node is null && this._buckets.Count >= settings.MaxKeys) {
            saturated = true;
            return RateLimitDecision.Denied(RateLimitRejectionReason.PartitionLimitReached, NextSlotAfter(now));
        }

        if(node is null) {
            this._buckets.Add(key, this._expiry.AddLast(new Entry(key, result.Next)));
        }
        else {
            this._expiry.Remove(node);
            node.Value = node.Value with { State = result.Next };
            this._expiry.AddLast(node);
        }
        return result.Decision;
    }

    internal RateLimitHeadroom Peek(string key, CancellationToken cancellationToken) {
        lock(this._gate) {
            cancellationToken.ThrowIfCancellationRequested();
            MonotonicTimestamp now = clock.GetMonotonicTimestamp();
            if(this._buckets.TryGetValue(key, out var node))
                return Inspect(node.Value.State, settings.Capacity, this._refillPerSecond, settings.Window, now);

            if(this._buckets.Count >= settings.MaxKeys) {
                TimeSpan delay = NextSlotAfter(now);
                if(delay > TimeSpan.Zero) return RateLimitHeadroom.Of(settings.Capacity, 0, delay);
            }

            return RateLimitHeadroom.Of(settings.Capacity, settings.Capacity, TimeSpan.Zero);
        }
    }

    internal int Count {
        get { lock(this._gate) return this._buckets.Count; }
    }

    internal void Reset() {
        lock(this._gate) {
            this._buckets.Clear();
            this._expiry.Clear();
        }
    }

    // Called only when tracking is full. Expiry order is the order of previous
    // successful charges under the same gate; views never edit that order.
    private TimeSpan NextSlotAfter(MonotonicTimestamp now) {
        TimeSpan idle = now - this._expiry.First!.Value.State.LastRefill;
        if(idle >= settings.Window) return TimeSpan.Zero;
        return settings.Window - (idle < TimeSpan.Zero ? TimeSpan.Zero : idle);
    }

    internal int PruneIdle() {
        int removed;
        lock(this._gate) {
            removed = Prune(clock.GetMonotonicTimestamp(), int.MaxValue);
        }
        RateLimitingMetrics.RecordPartitions(policy, removed, false, requestType);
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
