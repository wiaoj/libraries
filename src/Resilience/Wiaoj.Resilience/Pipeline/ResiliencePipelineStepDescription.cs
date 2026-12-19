namespace Wiaoj.Resilience;

/// <summary>A compiled layer's role and strategy binding, without policy identities.</summary>
/// <param name="Kind">The layer role.</param>
/// <param name="Binding">How the builder selected its strategy.</param>
public readonly record struct ResiliencePipelineStepDescription(
    ResiliencePipelineStepKind Kind,
    ResiliencePipelineStepBinding Binding);
