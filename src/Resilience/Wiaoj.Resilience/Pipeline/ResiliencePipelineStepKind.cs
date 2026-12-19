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
