using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace Wiaoj.Resilience.Internal;

internal sealed class DefaultResiliencePipelineFactory : IResiliencePipelineFactory {
    private readonly IServiceProvider _serviceProvider;
    private readonly PipelineResilienceOptions _options;
    private readonly ConcurrentDictionary<string, Lazy<IResiliencePipeline>> _resolvedPipelines = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Type, Lazy<IResiliencePipeline>> _resolvedTypedPipelines = new();
    private readonly Lazy<IResiliencePipeline?> _defaultPipeline;

    public DefaultResiliencePipelineFactory(
        IServiceProvider serviceProvider,
        IOptions<PipelineResilienceOptions> options) {
        Preca.ThrowIfNull(serviceProvider);
        Preca.ThrowIfNull(options);

        this._serviceProvider = serviceProvider;
        this._options = options.Value;
        this._defaultPipeline = new Lazy<IResiliencePipeline?>(() => this._options.DefaultPolicy?.Invoke(this._serviceProvider));
    }

    public IResiliencePipeline Create<TPolicy>() where TPolicy : notnull {
        Type policyType = typeof(TPolicy);
        if(this._resolvedTypedPipelines.TryGetValue(policyType, out Lazy<IResiliencePipeline>? published)) {
            return published.Value;
        }

        if(this._options.TypedPolicies.TryGetValue(policyType, out Func<IServiceProvider, IResiliencePipeline>? factory)) {
            return this.Resolve(policyType, this._resolvedTypedPipelines, factory);
        }

        throw new KeyNotFoundException($"Resilience pipeline policy for type '{policyType.FullName ?? policyType.Name}' was not found. Ensure it is registered via AddWiaojResilience.");
    }

    public IResiliencePipeline Create(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        if(this._resolvedPipelines.TryGetValue(policyName, out Lazy<IResiliencePipeline>? published)) {
            return published.Value;
        }

        if(this._options.Policies.TryGetValue(policyName, out Func<IServiceProvider, IResiliencePipeline>? factory)) {
            return this.Resolve(policyName, this._resolvedPipelines, factory);
        }

        throw new KeyNotFoundException($"Resilience pipeline policy '{policyName}' was not found. Ensure it is registered via AddWiaojResilience.");
    }

    private IResiliencePipeline Resolve<TKey>(TKey key, ConcurrentDictionary<TKey, Lazy<IResiliencePipeline>> registrations,
        Func<IServiceProvider, IResiliencePipeline> factory) where TKey : notnull {
        return registrations.GetOrAdd(key, static (cacheKey, state) => {
            // GetOrAdd may construct multiple Lazy objects, but losing entries never run the user's factory.
            Lazy<IResiliencePipeline>? entry = null;
            entry = new Lazy<IResiliencePipeline>(() => {
                try {
                    return state.Factory(state.Provider);
                }
                catch {
                    // Only the initializing factory may remove its own failed entry. For example,
                    // a recursive lookup rejected by Lazy.Value must not evict a successful outer build.
                    state.Registrations.TryRemove(new KeyValuePair<TKey, Lazy<IResiliencePipeline>>(cacheKey, entry!));
                    throw;
                }
            });
            return entry;
        }, (Registrations: registrations, Factory: factory, Provider: this._serviceProvider)).Value;
    }

    public IResiliencePipeline Create() {
        IResiliencePipeline? pipeline = this._defaultPipeline.Value
            ?? throw new InvalidOperationException("No default resilience pipeline is configured. Use UseDefaultPipeline during setup.");
        return pipeline;
    }
}