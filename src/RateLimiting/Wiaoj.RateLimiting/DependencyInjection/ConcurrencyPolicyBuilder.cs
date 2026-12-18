using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class ConcurrencyPolicyBuilder<TRequest> : IConcurrencyPolicyBuilder<TRequest>, IConcurrencyPartitionBuilder
    where TRequest : notnull {
    private Func<TRequest, object?>? _selector;
    private int _permits;
    private int _maxKeys;

    public IConcurrencyPolicyBuilder<TRequest> MaxConcurrency(int permits) {
        EnsureRootAvailable();
        SetLimit(permits, 1);
        return this;
    }

    public IConcurrencyPartitionBuilder PartitionBy<TKey>(Func<TRequest, TKey> selector) {
        EnsureRootAvailable();
        ArgumentNullException.ThrowIfNull(selector);
        PartitionKey.ValidateType(typeof(TKey));
        this._selector = request => selector(request);
        return this;
    }

    public IConcurrencyPolicyBuilder<TRequest> PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IConcurrencyPartitionBuilder> configure) {
        ArgumentNullException.ThrowIfNull(configure);
        configure(PartitionBy(selector));
        return this;
    }

    IConcurrencyPartitionBuilder IConcurrencyPartitionBuilder.MaxConcurrency(int permits, int maxActiveKeys) {
        if(this._selector is null || this._permits != 0) {
            throw new InvalidOperationException("Configure one limit for the selected partition.");
        }
        SetLimit(permits, maxActiveKeys);
        return this;
    }

    private void EnsureRootAvailable() {
        if(this._selector is not null || this._permits != 0) {
            throw new InvalidOperationException("Choose one policy-wide or partitioned concurrency limit.");
        }
    }

    private void SetLimit(int permits, int maxActiveKeys) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(permits);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxActiveKeys);
        this._permits = permits;
        this._maxKeys = maxActiveKeys;
    }

    internal void Validate() {
        if(this._permits == 0) throw new InvalidOperationException("Configure MaxConcurrency before using this policy.");
    }

    internal IConcurrencyLimiter<TRequest> Build(string name) {
        Validate();
        return new ConcurrencyLimiter<TRequest>(name, this._permits, this._maxKeys, this._selector);
    }
}
