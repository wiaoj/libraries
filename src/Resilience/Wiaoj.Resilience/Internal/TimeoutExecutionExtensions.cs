using System.Runtime.CompilerServices;

namespace Wiaoj.Resilience;

/// <summary>
/// Extension methods for executing asynchronous delegates under timeout protection with fallback capabilities.
/// </summary>
public static class TimeoutExecutionExtensions {
    /// <summary>
    /// Executes a delegate under timeout protection, returning a static fallback value if timed out or failed.
    /// </summary>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this ITimeoutStrategy timeoutStrategy,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {

        Preca.ThrowIfNull(timeoutStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await timeoutStrategy.ExecuteAsync(key, operation, cancellationToken).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackValue;
        }
    }

    /// <summary>
    /// Executes a delegate under timeout protection, invoking an asynchronous fallback factory if timed out or failed.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this ITimeoutStrategy timeoutStrategy,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {

        Preca.ThrowIfNull(timeoutStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await timeoutStrategy.ExecuteAsync(key, operation, cancellationToken).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch(Exception ex) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(ex, cancellationToken).ConfigureAwait(false);
        }
    }
    /// <summary>Executes a stateful operation with a fallback if the strategy fails.</summary>
    /// <typeparam name="TState">The state supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="timeoutStrategy">The strategy protecting the operation.</param>
    /// <param name="key">The resilience key for the operation.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackValue">The value to return on failure.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The operation result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of invoking the fallback.</exception>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this ITimeoutStrategy timeoutStrategy,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(timeoutStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await timeoutStrategy.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackValue;
        }
    }

    /// <summary>Executes a stateful operation with a fallback if the strategy fails.</summary>
    /// <typeparam name="TState">The state supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="timeoutStrategy">The strategy protecting the operation.</param>
    /// <param name="key">The resilience key for the operation.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackFactory">The asynchronous fallback, given the triggering exception.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The operation result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of invoking the fallback.</exception>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this ITimeoutStrategy timeoutStrategy,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(timeoutStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await timeoutStrategy.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception exception) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(exception, cancellationToken).ConfigureAwait(false);
        }
    }

}