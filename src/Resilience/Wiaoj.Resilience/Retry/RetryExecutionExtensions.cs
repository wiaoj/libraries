using System.Runtime.CompilerServices;

namespace Wiaoj.Resilience;

/// <summary>
/// Executes operations under retry protection, optionally returning a fallback after retry exhaustion.
/// </summary>
public static class RetryExecutionExtensions {
    /// <summary>
    /// Executes an operation with retry, using a fallback value if execution fails.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackValue">The value returned when fallback is needed.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    public static ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return retryStrategy.ExecuteWithFallbackAsync(key, operation, static (op, ct) => op(ct), fallbackValue, cancellationToken);
    }

    /// <summary>
    /// Executes an operation with retry, using an asynchronous fallback if execution fails.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackFactory">The asynchronous fallback, given the triggering exception.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    [OverloadResolutionPriority(1)]
    public static ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return retryStrategy.ExecuteWithFallbackAsync(key, operation, static (op, ct) => op(ct), fallbackFactory, cancellationToken);
    }

    /// <summary>
    /// Executes an operation with retry, using a fallback value if execution fails or the result is still retryable after exhaustion.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="shouldRetryResult">A side-effect-free predicate recognizing transient results. It also classifies the final result before fallback.</param>
    /// <param name="fallbackValue">The value returned when fallback is needed.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    public static ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return retryStrategy.ExecuteWithFallbackAsync(key, operation, static (op, ct) => op(ct), shouldRetryResult, fallbackValue, cancellationToken);
    }

    /// <summary>
    /// Executes an operation with retry, using an asynchronous fallback if execution fails or the result is still retryable after exhaustion.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="shouldRetryResult">A side-effect-free predicate recognizing transient results. It also classifies the final result before fallback.</param>
    /// <param name="fallbackFactory">The asynchronous fallback, given the triggering exception or <see langword="null"/> for an exhausted result.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    [OverloadResolutionPriority(1)]
    public static ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        Func<Exception?, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(operation);
        return retryStrategy.ExecuteWithFallbackAsync(key, operation, static (op, ct) => op(ct), shouldRetryResult, fallbackFactory, cancellationToken);
    }

    /// <summary>
    /// Executes an operation with retry, using a fallback value if execution fails.
    /// </summary>
    /// <typeparam name="TState">The state supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackValue">The value returned when fallback is needed.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(retryStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await retryStrategy.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackValue;
        }
    }

    /// <summary>
    /// Executes an operation with retry, using an asynchronous fallback if execution fails.
    /// </summary>
    /// <typeparam name="TState">The state supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackFactory">The asynchronous fallback, given the triggering exception.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(retryStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await retryStrategy.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception exception) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(exception, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes an operation with retry, using a fallback value if execution fails or the result is still retryable after exhaustion.
    /// </summary>
    /// <typeparam name="TState">The state supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="shouldRetryResult">A side-effect-free predicate recognizing transient results. It also classifies the final result before fallback.</param>
    /// <param name="fallbackValue">The value returned when fallback is needed.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(retryStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(shouldRetryResult);

        try {
            TResult result = await retryStrategy.ExecuteAsync(key, state, operation, shouldRetryResult, cancellationToken).ConfigureAwait(false);
            if(!shouldRetryResult(result)) {
                return result;
            }

            cancellationToken.ThrowIfCancellationRequested();
            return fallbackValue;
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackValue;
        }
    }

    /// <summary>
    /// Executes an operation with retry, using an asynchronous fallback if execution fails or the result is still retryable after exhaustion.
    /// </summary>
    /// <typeparam name="TState">The state supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="retryStrategy">The retry strategy.</param>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="shouldRetryResult">A side-effect-free predicate recognizing transient results. It also classifies the final result before fallback.</param>
    /// <param name="fallbackFactory">The asynchronous fallback, given the triggering exception or <see langword="null"/> for an exhausted result.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The successful result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of triggering a fallback.</exception>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this IRetryStrategy retryStrategy,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        Func<Exception?, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(retryStrategy);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(shouldRetryResult);
        Preca.ThrowIfNull(fallbackFactory);

        TResult result;
        bool exhausted;
        try {
            result = await retryStrategy.ExecuteAsync(key, state, operation, shouldRetryResult, cancellationToken).ConfigureAwait(false);
            exhausted = shouldRetryResult(result);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception exception) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(exception, cancellationToken).ConfigureAwait(false);
        }

        if(!exhausted) {
            return result;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await fallbackFactory(null, cancellationToken).ConfigureAwait(false);
    }
}
