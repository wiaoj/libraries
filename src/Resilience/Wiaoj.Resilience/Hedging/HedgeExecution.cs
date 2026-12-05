namespace Wiaoj.Resilience;

/// <summary>Separates returning the selected outcome from the settlement of all started work.</summary>
/// <typeparam name="TResult">The materialized attempt result.</typeparam>
public sealed class HedgeExecution<TResult> {
    internal HedgeExecution(Task<TResult> result, Task drained) {
        this.Result = result;
        this.Drained = drained;
    }

    /// <summary>Gets the selected outcome, which can finish while another attempt is still running.</summary>
    public Task<TResult> Result { get; }

    /// <summary>Gets a task that completes after all started attempt and admission callbacks have settled.</summary>
    /// <remarks>A callback that ignores cancellation can delay draining indefinitely.</remarks>
    public Task Drained { get; }
}
