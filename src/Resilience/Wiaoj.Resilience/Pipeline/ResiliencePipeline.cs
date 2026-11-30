using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Provides static entry points for creating <see cref="IResiliencePipeline"/> instances without dependency injection.
/// </summary>
public static class ResiliencePipeline {
    /// <summary>
    /// Gets a no-op pass-through <see cref="IResiliencePipeline"/> instance.
    /// </summary>
    public static IResiliencePipeline Empty { get; } = new CompositeResiliencePipeline([]);

    /// <summary>
    /// Gets a new <see cref="ResiliencePipelineBuilder"/> instance for composing a resilience pipeline.
    /// </summary>
    public static ResiliencePipelineBuilder Builder => new();
}