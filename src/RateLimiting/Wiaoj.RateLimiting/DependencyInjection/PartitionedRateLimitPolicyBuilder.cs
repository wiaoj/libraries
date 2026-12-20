using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class PartitionedRateLimitPolicyBuilder<TRequest>(int depth = 0, Func<TRequest, bool>? condition = null)
    : IPartitionedRateLimitPolicyBuilder<TRequest> where TRequest : notnull {
    private readonly List<(IPartitionSelector<TRequest>? Select, PartitionedRateLimitPolicyBuilder<TRequest> Child)> _children = [];
    private BucketSettings? _bucket;
    private bool _sealed;

    public IPartitionedRateLimitPolicyBuilder<TRequest> UseTokenBucket(int capacity, TimeSpan window, int maxKeys = 4096) {
        EnsureMutable();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxKeys);
        if(this._bucket != null) {
            throw new InvalidOperationException("Each partition scope supports a single bucket.");
        }
        this._bucket = new(capacity, window, depth == 0 ? 1 : maxKeys);
        return this;
    }

    public IPartitionedRateLimitPolicyBuilder<TRequest> When(
        Func<TRequest, bool> predicate, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentNullException.ThrowIfNull(configure);
        if(depth >= 8) throw new InvalidOperationException("At most eight partition or condition levels are supported.");
        PartitionedRateLimitPolicyBuilder<TRequest> branch = new(depth + 1, predicate);
        this._children.Add((null, branch));
        configure(branch);
        return this;
    }

    public IPartitionedRateLimitPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(selector);
        PartitionKey.ValidateType(typeof(TKey));
        if(depth >= 8) {
            throw new InvalidOperationException("At most eight partition or condition levels are supported.");
        }
        PartitionedRateLimitPolicyBuilder<TRequest> child = new(depth + 1);
        this._children.Add((PartitionKey.Selector(selector), child));
        return child;
    }

    public IPartitionedRateLimitPolicyBuilder<TRequest> PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure) {
        ArgumentNullException.ThrowIfNull(configure);
        configure(PartitionBy(selector));
        return this;
    }

    internal PartitionRule<TRequest, BucketSettings>[] Build() {
        List<PartitionRule<TRequest, BucketSettings>> rules = [];
        Flatten(rules, -1, null);
        return [.. rules];
    }

    private void Flatten(List<PartitionRule<TRequest, BucketSettings>> rules, int parent, IPartitionSelector<TRequest>? selector) {
        if(this._bucket == null && this._children.Count == 0) {
            throw new InvalidOperationException("Every leaf must configure a rate limit.");
        }
        if(rules.Count >= 64) {
            throw new InvalidOperationException("At most 64 scopes including the root are supported.");
        }
        this._sealed = true;
        int index = rules.Count;
        rules.Add(new(parent, selector, this._bucket, condition));
        foreach(var (select, child) in this._children) {
            child.Flatten(rules, index, select);
        }
        if(condition is not null) rules[index] = rules[index] with { SubtreeEnd = rules.Count };
    }

    private void EnsureMutable() {
        if(this._sealed) {
            throw new InvalidOperationException("The policy is already configured.");
        }
    }
}
