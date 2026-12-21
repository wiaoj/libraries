using Microsoft.Extensions.DependencyInjection;
using Wiaoj.DistributedCounter;
using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.DependencyInjection;

internal sealed class RateLimitPolicyBuilder : IRateLimitPolicyBuilder, INonComposableRateLimitPolicyBuilder {
    private Func<IServiceProvider, IRateLimitAlgorithm>? _algorithmFactory;
    private readonly bool _topLevelNamed;
    internal bool RequiresNonComposablePolicy { get; private set; }
    private readonly List<Func<IServiceProvider, IRateLimitAlgorithm, IRateLimitAlgorithm>> _decorators = [];
    private Action<CounterConfiguration>? _counterStorage;
    private bool _immediateCounterConfigured;

    public IServiceCollection Services { get; }
    public string PolicyName { get; }
    internal bool RequiresCounterFactory { get; private set; }
    internal HashSet<string> CounterNames { get; } = new(StringComparer.Ordinal);

    public RateLimitPolicyBuilder(IServiceCollection services, string policyName, bool topLevelNamed = false) {
        Preca.ThrowIfNull(services);
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        this.Services = services;
        this.PolicyName = policyName;
        this._topLevelNamed = topLevelNamed;
    }

    public IRateLimitPolicyBuilder UseAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        Preca.ThrowIfNull(factory);
        this.RequiresCounterFactory = false;
        this.RequiresNonComposablePolicy = false;
        this.CounterNames.Clear();
        this._algorithmFactory = factory;
        return this;
    }

    public IRateLimitPolicyBuilder UseNonComposableAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        if(!this._topLevelNamed)
            throw new InvalidOperationException("A non-composable algorithm requires a top-level named policy.");
        this.UseAlgorithm(factory);
        this.RequiresNonComposablePolicy = true;
        return this;
    }

    internal IRateLimitPolicyBuilder UseCounterAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory) {
        this.UseAlgorithm(factory);
        this.RequiresCounterFactory = true;
        this.CounterNames.Add(this.PolicyName);
        return this;
    }

    internal void RequireCounterFactory() => this.RequiresCounterFactory = true;

    /// <summary>
    /// Ensures the policy's counter is registered as immediate. Counter options use <c>Configure</c>,
    /// so explicit configuration registered later still wins; storage already selected is preserved.
    /// </summary>
    internal void EnsureImmediateCounter() {
        if(this._immediateCounterConfigured) return;
        this._immediateCounterConfigured = true;
        this.Services.Configure<DistributedCounterOptions>(options => {
            options.Registrations.TryGetValue(this.PolicyName, out CounterConfiguration? existing);
            CounterConfiguration? previous = existing?.DeepClone();
            options.AddImmediateCounter(this.PolicyName, configuration => {
                if(this._counterStorage is not null) {
                    this._counterStorage(configuration);
                    return;
                }

                // Keep storage registered before the policy existed; the strategy is still forced to Immediate.
                if(previous?.StorageKey is { } key) configuration.UseKeyedStorage(key);
                else if(previous?.StorageFactory is { } factory) configuration.UseStorage(factory);
                else if(previous?.StorageType is { } type) configuration.StorageType = type; // CounterConfiguration has no UseStorage(Type) overload.
            });
        });
    }

    /// <summary>
    /// Records the storage for this policy's counter. The last call wins and is applied together with
    /// the immediate strategy regardless of whether it runs before or after the algorithm.
    /// </summary>
    internal void ConfigureCounterStorage(Action<CounterConfiguration> configure) {
        Preca.ThrowIfNull(configure);
        this._counterStorage = configure;
        this.EnsureImmediateCounter();
    }

    public IRateLimitPolicyBuilder AddDecorator(Func<IServiceProvider, IRateLimitAlgorithm, IRateLimitAlgorithm> decorator) {
        Preca.ThrowIfNull(decorator);
        this._decorators.Add(decorator);
        return this;
    }

    internal Func<IServiceProvider, IRateLimitAlgorithm> Build() {
        if(this._algorithmFactory is null) {
            throw new InvalidOperationException($"No rate limiting algorithm was configured for policy '{this.PolicyName}'.");
        }

        if(this.RequiresNonComposablePolicy && this._decorators.Count != 0) {
            throw new InvalidOperationException($"Policy '{this.PolicyName}' does not support decorators.");
        }

        return sp => {
            IRateLimitAlgorithm algorithm = this._algorithmFactory(sp);
            for(int i = 0; i < this._decorators.Count; i++) {
                algorithm = this._decorators[i](sp, algorithm);
            }
            return algorithm;
        };
    }
}