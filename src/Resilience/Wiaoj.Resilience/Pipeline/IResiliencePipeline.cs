using System.Runtime.CompilerServices;

namespace Wiaoj.Resilience;

/// <summary>
/// Defines a composite resilience execution pipeline combining ordered strategies such as timeout, retry, and circuit breaker.
/// </summary>
public interface IResiliencePipeline {
    /// <summary>
    /// Executes the specified asynchronous operation through the configured resilience pipeline.
    /// </summary>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified stateful asynchronous operation through the configured resilience pipeline without closure allocations.
    /// </summary>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a non-returning asynchronous operation through the configured resilience pipeline.
    /// </summary>
    ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a stateful non-returning asynchronous operation through the configured resilience pipeline without closure allocations.
    /// </summary>
    ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Strongly-typed wrapper for injecting resilience pipelines scoped to a specific marker policy.
/// </summary>
/// <typeparam name="TPolicy">The marker type representing the policy category.</typeparam>
public interface IResiliencePipeline<TPolicy> : IResiliencePipeline where TPolicy : notnull;