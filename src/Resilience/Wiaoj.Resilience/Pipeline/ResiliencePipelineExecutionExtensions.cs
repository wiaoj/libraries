using System.Runtime.CompilerServices;

namespace Wiaoj.Resilience;

/// <summary>
/// Extension methods for executing asynchronous delegates through an <see cref="IResiliencePipeline"/> with graceful fallback degradation.
/// </summary>
public static class ResiliencePipelineExecutionExtensions {
    /// <summary>
    /// Executes a delegate through the pipeline, returning a static fallback value if execution fails.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="pipeline">The resilience pipeline instance.</param>
    /// <param name="key">The target service or operation key.</param>
    /// <param name="operation">The asynchronous operation delegate.</param>
    /// <param name="fallbackValue">The static value to return if execution fails.</param>
    /// <param name="cancellationToken">A token to observe for caller cancellation requests.</param>
    /// <returns>The operation result, or <paramref name="fallbackValue"/> if execution failed.</returns>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IResiliencePipeline pipeline,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(pipeline);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await pipeline.ExecuteAsync(key, operation, cancellationToken).ConfigureAwait(false);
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
    /// Executes a delegate through the pipeline, invoking an asynchronous fallback factory if execution fails.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="pipeline">The resilience pipeline instance.</param>
    /// <param name="key">The target service or operation key.</param>
    /// <param name="operation">The asynchronous operation delegate.</param>
    /// <param name="fallbackFactory">The fallback factory delegate receiving the triggering exception.</param>
    /// <param name="cancellationToken">A token to observe for caller cancellation requests.</param>
    /// <returns>The operation result or the value produced by <paramref name="fallbackFactory"/>.</returns>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this IResiliencePipeline pipeline,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(pipeline);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await pipeline.ExecuteAsync(key, operation, cancellationToken).ConfigureAwait(false);
        }
        catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch(Exception ex) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(ex, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Executes a stateful delegate through the pipeline, returning a static fallback value if execution fails.
    /// </summary>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this IResiliencePipeline pipeline,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(pipeline);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await pipeline.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch {
            cancellationToken.ThrowIfCancellationRequested();
            return fallbackValue;
        }
    }

    /// <summary>
    /// Executes a stateful delegate through the pipeline, invoking an asynchronous fallback factory if execution fails.
    /// </summary>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this IResiliencePipeline pipeline,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(pipeline);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await pipeline.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception ex) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(ex, cancellationToken).ConfigureAwait(false);
        }
    }
}