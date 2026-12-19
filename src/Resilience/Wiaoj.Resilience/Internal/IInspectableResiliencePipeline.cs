namespace Wiaoj.Resilience.Internal;

internal interface IInspectableResiliencePipeline {
    bool TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> steps);
}
