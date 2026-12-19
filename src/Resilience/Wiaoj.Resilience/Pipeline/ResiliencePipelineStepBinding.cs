namespace Wiaoj.Resilience;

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
