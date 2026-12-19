using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>The role of a compiled core resilience pipeline layer.</summary>
public enum ResiliencePipelineStepKind {
    /// <summary>A time limit around the inner operation.</summary>
    Timeout,
    /// <summary>A policy governing additional attempts.</summary>
    Retry,
    /// <summary>Admission and outcome bookkeeping for a circuit breaker.</summary>
    CircuitBreaker
}

/// <summary>How the builder selected the strategy for a compiled layer.</summary>
public enum ResiliencePipelineStepBinding {
    /// <summary>Constructed by the builder from its configuration.</summary>
    Configured,
    /// <summary>A concrete strategy instance supplied by the caller.</summary>
    Instance,
    /// <summary>Resolved from the default dependency injection policy.</summary>
    Default,
    /// <summary>Resolved from a named dependency injection policy.</summary>
    Named,
    /// <summary>Resolved from a typed dependency injection policy.</summary>
    Typed
}

/// <summary>A compiled layer's role and strategy binding, without policy identities.</summary>
/// <param name="Kind">The layer role.</param>
/// <param name="Binding">How the builder selected its strategy.</param>
public readonly record struct ResiliencePipelineStepDescription(
    ResiliencePipelineStepKind Kind,
    ResiliencePipelineStepBinding Binding);

/// <summary>Reads structural metadata from an already-built resilience pipeline.</summary>
public static class ResiliencePipelineInspectionExtensions {
    /// <summary>Reads an immutable snapshot of core layers in outermost-to-innermost execution order.</summary>
    /// <param name="pipeline">An already-resolved pipeline instance.</param>
    /// <param name="steps">Layer descriptions, or an empty collection if the pipeline is not inspectable.</param>
    /// <returns>True for supported built-in pipelines, including an empty pipeline; false for opaque custom implementations.</returns>
    /// <remarks>
    /// Does not resolve policies or inspect a strategy's state and never invokes application callbacks.
    /// Does not include request keys, policy names, type names, nested strategy internals, or external execution wrappers.
    /// </remarks>
    public static bool TryDescribeSteps(this IResiliencePipeline pipeline, out IReadOnlyList<ResiliencePipelineStepDescription> steps) {
        Preca.ThrowIfNull(pipeline);
        if(pipeline is IInspectableResiliencePipeline inspectable) {
            return inspectable.TryDescribeSteps(out steps);
        }

        steps = [];
        return false;
    }
}
