using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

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
