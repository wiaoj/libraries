using Wiaoj.Resilience;

namespace Wiaoj.LoadBalancing.Resilience;

/// <summary>A circuit refusal after a lease was reserved, carrying only bounded policy values.</summary>
/// <remarks>
/// The endpoint lease is always released before this value is produced. A refusal is not a backend
/// failure observation and is never reported back to the circuit or to the pool's passive health.
/// </remarks>
public readonly record struct LoadBalancingResilienceRejection(
    EndpointId EndpointId,
    CircuitState CircuitState,
    TimeSpan? RetryAfter);

/// <summary>Either a normal load-balancing execution outcome or a circuit refusal.</summary>
/// <remarks>
/// The default value is not a decision. Use <see cref="IsCircuitDenied"/> and
/// <see cref="IsExecution"/> before reading either payload.
/// </remarks>
public readonly struct LoadBalancingResilienceResult<TResult> {
    private readonly LoadBalancingExecutionResult<TResult> _execution;

    private LoadBalancingResilienceResult(
        LoadBalancingExecutionResult<TResult> execution, LoadBalancingResilienceRejection? rejection, bool isExecution) {
        _execution = execution;
        Rejection = rejection;
        IsExecution = isExecution;
    }

    /// <summary>The execution outcome when <see cref="IsExecution"/> is true.</summary>
    public LoadBalancingExecutionResult<TResult> Execution =>
        IsExecution ? _execution : throw new InvalidOperationException("Only an execution result has an execution outcome.");

    /// <summary>The circuit refusal when <see cref="IsCircuitDenied"/> is true.</summary>
    public LoadBalancingResilienceRejection? Rejection { get; }

    /// <summary>Whether this value carries a completed, denied or expired execution.</summary>
    public bool IsExecution { get; }

    /// <summary>Whether this value carries a circuit refusal.</summary>
    public bool IsCircuitDenied => Rejection is not null;

    /// <summary>Wraps a normal execution outcome.</summary>
    public static LoadBalancingResilienceResult<TResult> FromExecution(LoadBalancingExecutionResult<TResult> execution) =>
        new(execution, rejection: null, isExecution: true);

    /// <summary>Wraps a circuit refusal after its endpoint lease has been released.</summary>
    public static LoadBalancingResilienceResult<TResult> CircuitDenied(LoadBalancingResilienceRejection rejection) =>
        new(default, rejection, isExecution: false);
}
