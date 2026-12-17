namespace Wiaoj.RateLimiting.Internal;

internal sealed record PartitionRule<TRequest>(int Parent, Func<TRequest, object?>? Select, BucketSettings? Bucket);

internal sealed class PartitionedRateLimiter<TRequest>(string name, PartitionRule<TRequest>[] rules, TimeProvider clock)
    : IPartitionedRateLimiter<TRequest> where TRequest : notnull {
    private readonly string _root = PartitionKey.Root(name);
    private readonly BoundedTokenBuckets?[] _buckets = rules.Select(rule =>
        rule.Bucket is null ? null : new BoundedTokenBuckets(name, rule.Bucket, clock)).ToArray();

    public ValueTask<RateLimitDecision> TryAcquireAsync(TRequest request, int cost = 1, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();

        if(rules.Length == 1) {
            return ValueTask.FromResult(this._buckets[0]!.Charge(this._root, cost));
        }

        string[] keys = PartitionKey.Resolve(this._root, rules, request);
        long remaining = long.MaxValue;
        for(int i = 0; i < rules.Length; i++) {
            if(this._buckets[i] is not { } buckets) {
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            RateLimitDecision decision = buckets.Charge(keys[i], cost);
            if(!decision.IsAllowed) {
                return ValueTask.FromResult(decision);
            }
            remaining = Math.Min(remaining, decision.Remaining!.Value);
        }
        return ValueTask.FromResult(RateLimitDecision.Allowed(remaining));
    }

    public int PruneIdle() {
        int removed = 0;
        foreach(BoundedTokenBuckets? buckets in this._buckets) {
            removed += buckets?.PruneIdle() ?? 0;
        }
        return removed;
    }
}
