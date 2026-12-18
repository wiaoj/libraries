using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class ConcurrencyPolicyBuilder<TRequest>(int depth = 0)
    : IConcurrencyPolicyBuilder<TRequest>, IConcurrencyPartitionBuilder<TRequest> where TRequest : notnull {
    private readonly List<(Func<TRequest, object?> Select, ConcurrencyPolicyBuilder<TRequest> Child)> _children = [];
    private ConcurrencySettings? _limit;
    private bool _sealed;

    IConcurrencyPolicyBuilder<TRequest> IConcurrencyPolicyBuilder<TRequest>.MaxConcurrency(int permits) {
        SetLimit(permits, 1);
        return this;
    }

    IConcurrencyPartitionBuilder IConcurrencyPartitionBuilder.MaxConcurrency(int permits, int maxActiveKeys) =>
        MaxConcurrency(permits, maxActiveKeys);

    public IConcurrencyPartitionBuilder<TRequest> MaxConcurrency(int permits, int maxActiveKeys) {
        SetLimit(permits, maxActiveKeys);
        return this;
    }

    private void SetLimit(int permits, int maxActiveKeys) {
        EnsureMutable();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permits);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxActiveKeys);
        if(this._limit is not null) throw new InvalidOperationException("Only one limit is allowed per scope.");
        this._limit = new(permits, maxActiveKeys);
    }

    public IConcurrencyPartitionBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector) {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(selector);
        PartitionKey.ValidateType(typeof(TKey));
        if(depth >= 8) throw new InvalidOperationException("At most eight partition levels are supported.");
        ConcurrencyPolicyBuilder<TRequest> child = new(depth + 1);
        this._children.Add((request => selector(request), child));
        return child;
    }

    public IConcurrencyPolicyBuilder<TRequest> PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IConcurrencyPartitionBuilder<TRequest>> configure) {
        ArgumentNullException.ThrowIfNull(configure);
        configure(PartitionBy(selector));
        return this;
    }

    IConcurrencyPartitionBuilder<TRequest> IConcurrencyPartitionBuilder<TRequest>.PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IConcurrencyPartitionBuilder<TRequest>> configure) {
        PartitionBy(selector, configure);
        return this;
    }

    private void EnsureMutable() {
        if(this._sealed) throw new InvalidOperationException("The policy is already configured.");
    }

    internal PartitionRule<TRequest, ConcurrencySettings>[] Compile() {
        List<PartitionRule<TRequest, ConcurrencySettings>> rules = [];
        Flatten(rules, -1, null);
        return [.. rules];
    }

    private void Flatten(List<PartitionRule<TRequest, ConcurrencySettings>> rules, int parent, Func<TRequest, object?>? select) {
        if(this._limit is null && this._children.Count == 0) {
            throw new InvalidOperationException("Every leaf must configure MaxConcurrency.");
        }
        if(rules.Count >= 64) throw new InvalidOperationException("At most 64 scopes including the root are supported.");
        this._sealed = true;
        int index = rules.Count;
        rules.Add(new(parent, select, this._limit));
        foreach(var (selector, child) in this._children) child.Flatten(rules, index, selector);
    }
}
