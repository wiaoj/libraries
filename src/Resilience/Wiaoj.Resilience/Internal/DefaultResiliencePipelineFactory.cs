using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace Wiaoj.Resilience.Internal;

internal sealed class DefaultResiliencePipelineFactory : IResiliencePipelineFactory {
    private readonly IServiceProvider _serviceProvider;
    private readonly PipelineResilienceOptions _options;
    private readonly ConcurrentDictionary<string, IResiliencePipeline> _resolvedPipelines = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Type, IResiliencePipeline> _resolvedTypedPipelines = new();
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
        return this._resolvedTypedPipelines.GetOrAdd(typeof(TPolicy), policyType => {
            if(this._options.TypedPolicies.TryGetValue(policyType, out Func<IServiceProvider, IResiliencePipeline>? factory)) {
                return factory(this._serviceProvider);
            }

            throw new KeyNotFoundException($"Resilience pipeline policy for type '{policyType.FullName ?? policyType.Name}' was not found. Ensure it is registered via AddWiaojResilience.");
        });
    }

    public IResiliencePipeline Create(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        return this._resolvedPipelines.GetOrAdd(policyName, name => {
            if(this._options.Policies.TryGetValue(name, out Func<IServiceProvider, IResiliencePipeline>? factory)) {
                return factory(this._serviceProvider);
            }

            throw new KeyNotFoundException($"Resilience pipeline policy '{name}' was not found. Ensure it is registered via AddWiaojResilience.");
        });
    }

    public IResiliencePipeline Create() {
        IResiliencePipeline? pipeline = this._defaultPipeline.Value
            ?? throw new InvalidOperationException("No default resilience pipeline is configured. Use UseDefaultPipeline during setup.");
        return pipeline;
    }
}