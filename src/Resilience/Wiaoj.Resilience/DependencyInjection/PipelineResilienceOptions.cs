namespace Wiaoj.Resilience;

/// <summary>
/// Configuration container holding registered composite resilience pipeline factories.
/// </summary>
public sealed class PipelineResilienceOptions {
    /// <summary>
    /// Gets the registered named pipeline factories indexed by policy name.
    /// </summary>
    public Dictionary<string, Func<IServiceProvider, IResiliencePipeline>> Policies { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the registered strongly-typed pipeline factories indexed by marker type.
    /// </summary>
    public Dictionary<Type, Func<IServiceProvider, IResiliencePipeline>> TypedPolicies { get; init; } = [];

    /// <summary>
    /// Gets or sets the fallback default resilience pipeline factory delegate.
    /// </summary>
    public Func<IServiceProvider, IResiliencePipeline>? DefaultPolicy { get; set; }
}