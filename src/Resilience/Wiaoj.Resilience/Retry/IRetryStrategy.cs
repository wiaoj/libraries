using System.Runtime.CompilerServices;

namespace Wiaoj.Resilience;

/// <summary>
/// Defines an execution strategy that automatically retries transient failures according to configured backoff rules.
/// </summary>
public interface IRetryStrategy {
    /// <summary>
    /// Executes the specified asynchronous operation, retrying transient exceptions until completion or retry exhaustion.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>The successful result or the final result when result-based retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified stateful asynchronous operation with state supplied separately, retrying transient exceptions until completion or retry exhaustion.
    /// </summary>
    /// <typeparam name="TState">The state type supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state supplied to the operation.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>The successful result or the final result when result-based retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified asynchronous operation, retrying on transient exceptions or when <paramref name="shouldRetryResult"/> returns <see langword="true"/>.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="shouldRetryResult">A predicate identifying transient results. When retries are exhausted, the last result is returned.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>The successful result or the final result when result-based retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the specified stateful asynchronous operation with state supplied separately, retrying on transient exceptions or when <paramref name="shouldRetryResult"/> returns <see langword="true"/>.
    /// </summary>
    /// <typeparam name="TState">The state type supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state supplied to the operation.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="shouldRetryResult">A predicate identifying transient results. When retries are exhausted, the last result is returned.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>The successful result or the final result when result-based retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a non-returning asynchronous operation, retrying transient exceptions until completion or retry exhaustion.
    /// </summary>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>A task that completes when the operation succeeds or retry execution ends.</returns>
    ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a stateful non-returning asynchronous operation with state supplied separately, retrying transient exceptions until completion or retry exhaustion.
    /// </summary>
    /// <typeparam name="TState">The state type supplied to the operation.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state supplied to the operation.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>A task that completes when the operation succeeds or retry execution ends.</returns>
    ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Strongly-typed wrapper for injecting retry strategies scoped to a specific marker policy.
/// </summary>
/// <typeparam name="TPolicy">The marker type representing the policy category.</typeparam>
public interface IRetryStrategy<TPolicy> : IRetryStrategy where TPolicy : notnull;