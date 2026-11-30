using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace Wiaoj.Resilience.Internal;

internal sealed class DefaultRetryStrategyFactory : IRetryStrategyFactory {
    private readonly IServiceProvider _serviceProvider;
    private readonly RetryResilienceOptions _options;
    private readonly ConcurrentDictionary<string, IRetryStrategy> _resolvedStrategies = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Type, IRetryStrategy> _resolvedTypedStrategies = new();
    private readonly Lazy<IRetryStrategy?> _defaultStrategy;

    public DefaultRetryStrategyFactory(
        IServiceProvider serviceProvider,
        IOptions<RetryResilienceOptions> options) {
        Preca.ThrowIfNull(serviceProvider);
        Preca.ThrowIfNull(options);

        this._serviceProvider = serviceProvider;
        this._options = options.Value;
        this._defaultStrategy = new Lazy<IRetryStrategy?>(() => this._options.DefaultPolicy?.Invoke(this._serviceProvider));
    }

    public IRetryStrategy Create<TPolicy>() where TPolicy : notnull {
        return this._resolvedTypedStrategies.GetOrAdd(typeof(TPolicy), policyType => {
            if(this._options.TypedPolicies.TryGetValue(policyType, out Func<IServiceProvider, IRetryStrategy>? factory)) {
                return factory(this._serviceProvider);
            }

            throw new KeyNotFoundException($"Retry policy for type '{policyType.FullName ?? policyType.Name}' was not found. Ensure it is registered via AddWiaojResilience.");
        });
    }

    public IRetryStrategy Create(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        return this._resolvedStrategies.GetOrAdd(policyName, name => {
            if(this._options.Policies.TryGetValue(name, out Func<IServiceProvider, IRetryStrategy>? factory)) {
                return factory(this._serviceProvider);
            }

            throw new KeyNotFoundException($"Retry policy '{name}' was not found. Ensure it is registered via AddWiaojResilience.");
        });
    }

    public IRetryStrategy Create() {
        IRetryStrategy? strategy = this._defaultStrategy.Value;
        if(strategy is null) {
            throw new InvalidOperationException("No default retry policy is configured. Use UseDefaultRetry during setup.");
        }

        return strategy;
    }
}