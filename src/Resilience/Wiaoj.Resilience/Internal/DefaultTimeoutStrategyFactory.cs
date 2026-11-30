using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace Wiaoj.Resilience.Internal;

internal sealed class DefaultTimeoutStrategyFactory : ITimeoutStrategyFactory {
    // Empty is reserved for the single fallback; arbitrary unknown names are never cached.
    private const string DefaultCacheKey = "";
    private readonly IServiceProvider _serviceProvider;
    private readonly ResilienceOptions _options;
    private readonly ConcurrentDictionary<string, Lazy<ITimeoutStrategy>> _resolvedStrategies;

    public DefaultTimeoutStrategyFactory(
        IServiceProvider serviceProvider,
        IOptions<ResilienceOptions> options) {
        Preca.ThrowIfNull(serviceProvider);
        Preca.ThrowIfNull(options);

        this._serviceProvider = serviceProvider;
        this._options = options.Value;
        this._resolvedStrategies = new(this._options.TimeoutPolicies.Comparer);
    }

    public ITimeoutStrategy Create<TPolicy>() where TPolicy : notnull {
        return Create(typeof(TPolicy).Name);
    }

    public ITimeoutStrategy Create(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        if(this._options.TimeoutPolicies.TryGetValue(policyName, out Func<IServiceProvider, ITimeoutStrategy>? factory)) {
            return this.Resolve(policyName, factory);
        }

        if(this._options.DefaultTimeoutPolicy is { } fallback) {
            return this.Resolve(DefaultCacheKey, fallback);
        }

        throw new InvalidOperationException($"No timeout policy named '{policyName}' was registered and no default timeout policy was configured.");
    }

    private ITimeoutStrategy Resolve(string cacheKey, Func<IServiceProvider, ITimeoutStrategy> factory) {
        // GetOrAdd can create more than one Lazy, but only the stored Lazy runs its factory.
        Lazy<ITimeoutStrategy> strategy = this._resolvedStrategies.GetOrAdd(cacheKey,
            static (_, args) => new Lazy<ITimeoutStrategy>(() => args.Factory(args.Provider)),
            (Factory: factory, Provider: this._serviceProvider));

        try {
            return strategy.Value;
        }
        catch {
            // Evict only this failed entry so a later request can retry initialization.
            this._resolvedStrategies.TryRemove(new KeyValuePair<string, Lazy<ITimeoutStrategy>>(cacheKey, strategy));
            throw;
        }
    }
}

internal sealed class TypedTimeoutStrategyWrapper<TPolicy>(ITimeoutStrategyFactory factory)
    : ITimeoutStrategy<TPolicy> where TPolicy : notnull {
    private readonly Lazy<ITimeoutStrategy> _inner = new(() => factory.Create(typeof(TPolicy).Name));

    public ValueTask<TResult> ExecuteAsync<TResult>(string key, Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default)
        => this._inner.Value.ExecuteAsync(key, operation, cancellationToken);

    public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default)
        => this._inner.Value.ExecuteAsync(key, operation, cancellationToken);

    public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default)
        => this._inner.Value.ExecuteAsync(key, state, operation, cancellationToken);

    public ValueTask ExecuteAsync<TState>(string key, TState state,
        Func<TState, CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default)
        => this._inner.Value.ExecuteAsync(key, state, operation, cancellationToken);
}
