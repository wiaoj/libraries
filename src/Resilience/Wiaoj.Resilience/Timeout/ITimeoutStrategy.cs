using System.Runtime.CompilerServices;

namespace Wiaoj.Resilience;

/// <summary>
/// Defines an execution strategy that bounds asynchronous operations within a temporal deadline.
/// </summary>
public interface ITimeoutStrategy {
    /// <summary>
    /// Executes the specified asynchronous operation within the configured timeout boundary.
    /// </summary>
    /// <typeparam name="TResult">The operation return type.</typeparam>
    /// <param name="key">The identifier key of the target service or operation.</param>
    /// <param name="operation">The asynchronous delegate to execute.</param>
    /// <param name="cancellationToken">A token to observe for caller cancellation requests.</param>
    /// <returns>A task representing the result of the operation.</returns>
    /// <exception cref="TimeoutException">Thrown when the operation exceeds the configured deadline.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels the operation before completion.</exception>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a non-returning asynchronous operation within the configured timeout boundary.
    /// </summary>
    /// <param name="key">The identifier key of the target service or operation.</param>
    /// <param name="operation">The asynchronous delegate to execute.</param>
    /// <param name="cancellationToken">A token to observe for caller cancellation requests.</param>
    /// <returns>A task representing the asynchronous execution.</returns>
    /// <exception cref="TimeoutException">Thrown when the operation exceeds the configured deadline.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels the operation before completion.</exception>
    ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes an asynchronous operation within the configured deadline with explicit caller state.
    /// </summary>
    /// <typeparam name="TState">The type of the state passed to the operation.</typeparam>
    /// <typeparam name="TResult">The result type of the operation.</typeparam>
    /// <param name="key">The key identifying the protected operation.</param>
    /// <param name="state">The value passed to the operation; it may be <see langword="null"/> for a nullable state type.</param>
    /// <param name="operation">The asynchronous callback receiving the state and execution token.</param>
    /// <param name="cancellationToken">A token that observes cancellation requested by the caller.</param>
    /// <returns>The operation result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="key"/> or <paramref name="operation"/> is null.</exception>
    /// <exception cref="TimeoutException">Thrown when the operation observes cancellation from the configured deadline.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels execution.</exception>
    /// <remarks>Pass a static callback to avoid capturing state. Implementations that only support the original overloads use a compatibility adapter.</remarks>
    [OverloadResolutionPriority(1)]
    ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return this.ExecuteAsync(key, ct => operation(state, ct), cancellationToken);
    }

    /// <summary>
    /// Executes an asynchronous operation within the configured deadline with explicit caller state.
    /// </summary>
    /// <typeparam name="TState">The type of the state passed to the operation.</typeparam>
    /// <param name="key">The key identifying the protected operation.</param>
    /// <param name="state">The value passed to the operation; it may be <see langword="null"/> for a nullable state type.</param>
    /// <param name="operation">The asynchronous callback receiving the state and execution token.</param>
    /// <param name="cancellationToken">A token that observes cancellation requested by the caller.</param>
    /// <returns>A task representing completion of the operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="key"/> or <paramref name="operation"/> is null.</exception>
    /// <exception cref="TimeoutException">Thrown when the operation observes cancellation from the configured deadline.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels execution.</exception>
    /// <remarks>Pass a static callback to avoid capturing state. Implementations that only support the original overloads use a compatibility adapter.</remarks>
    ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return this.ExecuteAsync(key, ct => operation(state, ct), cancellationToken);
    }
}

/// <summary>
/// Defines a typed execution strategy that bounds asynchronous operations within a temporal deadline for a specific policy.
/// </summary>
/// <typeparam name="TPolicy">The policy type.</typeparam>
public interface ITimeoutStrategy<TPolicy> : ITimeoutStrategy where TPolicy : notnull;
