using System.Diagnostics;
using System.Runtime.CompilerServices;
using Wiaoj.Preconditions;
using Wiaoj.Resilience.Diagnostics;

namespace Wiaoj.Resilience;

/// <summary>
/// Extension methods for executing asynchronous delegates under circuit breaker protection with optional graceful fallback degradation.
/// </summary>
/// <remarks>
/// <para>
/// Only the operation is inside the <c>try</c>. Recording its outcome with the breaker happens after, and can never
/// change what the caller sees: once the operation has run, its result — or its own exception — is what comes back.
/// </para>
/// <para>
/// Recording used to share the operation's <c>try</c>. When the breaker's store was unreachable, a successful
/// operation's <c>OnSuccessAsync</c> threw, the <c>catch</c> recorded a failure, and the caller received an exception
/// for work that had completed. A caller that retries on exception — the normal response — then ran a non-idempotent
/// operation a second time.
/// </para>
/// <para>
/// Acquiring still throws when the store is unreachable: at that point the operation has not run, so nothing is
/// repeated. Wrap the breaker in <see cref="ResilientCircuitBreaker"/> to let calls through instead.
/// </para>
/// </remarks>
public static class CircuitBreakerExecutionExtensions {
    /// <summary>
    /// Executes a delegate under circuit breaker protection, automatically recording success or failure outcomes.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="circuitBreaker">The circuit breaker instance.</param>
    /// <param name="key">The target service key.</param>
    /// <param name="operation">The asynchronous operation delegate.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns>The result produced by the operation, even when its success could not be recorded.</returns>
    /// <exception cref="ArgumentNullException">Thrown when any required parameter is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is null, empty, or whitespace.</exception>
    /// <exception cref="CircuitBreakerOpenException">Thrown when the circuit is open.</exception>
    public static ValueTask<TResult> ExecuteAsync<TResult>(
        this ICircuitBreaker circuitBreaker,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {

        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        return circuitBreaker.ExecuteAsync(key, operation, static (callback, ct) => callback(ct), cancellationToken);
    }

    /// <summary>Executes a stateful operation under circuit breaker protection.</summary>
    /// <typeparam name="TState">The type of the state passed to the callback.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="circuitBreaker">The circuit breaker instance.</param>
    /// <param name="key">The key identifying the protected operation.</param>
    /// <param name="state">The state passed to the callback.</param>
    /// <param name="operation">The callback receiving the state and caller cancellation token.</param>
    /// <param name="cancellationToken">A token that observes cancellation requested by the caller.</param>
    /// <returns>The operation result.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when the breaker, key, or callback is null.</exception>
    /// <exception cref="CircuitBreakerOpenException">Thrown when the circuit denies execution.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels execution.</exception>
    [OverloadResolutionPriority(1)]
    public static ValueTask<TResult> ExecuteAsync<TState, TResult>(
        this ICircuitBreaker circuitBreaker,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(circuitBreaker);
        return circuitBreaker.ExecuteAsync(key, state, operation, cancellationToken);
    }

    internal static async ValueTask<TResult> ExecuteCoreAsync<TState, TResult>(
        ICircuitBreaker circuitBreaker,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken) {

        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        cancellationToken.ThrowIfCancellationRequested();

        Activity? parent = Activity.Current;
        Activity? activity = ResilienceTracing.StartExecution();
        bool cancelledBeforeDispatch = false;
        try {
            CircuitProbeAdmission admission = await AcquireAsync(circuitBreaker, key, activity, cancellationToken).ConfigureAwait(false);

            if(cancellationToken.IsCancellationRequested) {
                cancelledBeforeDispatch = true;
                await CancelBeforeDispatchAsync(admission, key, activity, cancellationToken).ConfigureAwait(false);
            }

            EnsureAllowed(admission.Decision, activity, key);
            TResult result;
            try {
                result = await operation(state, cancellationToken).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                ResilienceTracing.MarkCancelled(activity);
                throw;
            }
            catch(Exception exception) {
                if(exception is not CircuitAttemptSettledException)
                    await RecordFailureAsync(circuitBreaker, key, activity, exception, cancellationToken).ConfigureAwait(false);
                throw;
            }

            await RecordSuccessAsync(circuitBreaker, key, activity, cancellationToken).ConfigureAwait(false);
            return result;
        } finally {
            if(cancelledBeforeDispatch && activity is not null) {
                PipelineBoundaryActivity.StopAndRestore(activity, parent);
            }
            else {
                activity?.Dispose();
            }
        }
    }

    /// <summary>
    /// Executes a non-returning delegate under circuit breaker protection.
    /// </summary>
    /// <param name="circuitBreaker">The circuit breaker instance.</param>
    /// <param name="key">The target service key.</param>
    /// <param name="operation">The asynchronous operation delegate.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns>A task that completes when the operation has, even when its success could not be recorded.</returns>
    /// <exception cref="ArgumentNullException">Thrown when any required parameter is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is null, empty, or whitespace.</exception>
    /// <exception cref="CircuitBreakerOpenException">Thrown when the circuit is open.</exception>
    public static ValueTask ExecuteAsync(
        this ICircuitBreaker circuitBreaker,
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {

        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        return circuitBreaker.ExecuteAsync(key, operation, static (callback, ct) => callback(ct), cancellationToken);
    }

    /// <summary>Executes a stateful operation under circuit breaker protection.</summary>
    /// <typeparam name="TState">The type of the state passed to the callback.</typeparam>
    /// <param name="circuitBreaker">The circuit breaker instance.</param>
    /// <param name="key">The key identifying the protected operation.</param>
    /// <param name="state">The state passed to the callback.</param>
    /// <param name="operation">The callback receiving the state and caller cancellation token.</param>
    /// <param name="cancellationToken">A token that observes cancellation requested by the caller.</param>
    /// <returns>A task representing completion of the operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when the breaker, key, or callback is null.</exception>
    /// <exception cref="CircuitBreakerOpenException">Thrown when the circuit denies execution.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the caller cancels execution.</exception>
    public static ValueTask ExecuteAsync<TState>(
        this ICircuitBreaker circuitBreaker,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(circuitBreaker);
        return circuitBreaker.ExecuteAsync(key, state, operation, cancellationToken);
    }

    internal static async ValueTask ExecuteCoreAsync<TState>(
        ICircuitBreaker circuitBreaker,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken) {

        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        cancellationToken.ThrowIfCancellationRequested();

        Activity? parent = Activity.Current;
        Activity? activity = ResilienceTracing.StartExecution();
        bool cancelledBeforeDispatch = false;
        try {
            CircuitProbeAdmission admission = await AcquireAsync(circuitBreaker, key, activity, cancellationToken).ConfigureAwait(false);

            if(cancellationToken.IsCancellationRequested) {
                cancelledBeforeDispatch = true;
                await CancelBeforeDispatchAsync(admission, key, activity, cancellationToken).ConfigureAwait(false);
            }

            EnsureAllowed(admission.Decision, activity, key);
            try {
                await operation(state, cancellationToken).ConfigureAwait(false);
            }
            catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                ResilienceTracing.MarkCancelled(activity);
                throw;
            }
            catch(Exception exception) {
                if(exception is not CircuitAttemptSettledException)
                    await RecordFailureAsync(circuitBreaker, key, activity, exception, cancellationToken).ConfigureAwait(false);
                throw;
            }

            await RecordSuccessAsync(circuitBreaker, key, activity, cancellationToken).ConfigureAwait(false);
        } finally {
            if(cancelledBeforeDispatch && activity is not null) {
                PipelineBoundaryActivity.StopAndRestore(activity, parent);
            }
            else {
                activity?.Dispose();
            }
        }
    }

    /// <summary>
    /// Executes a delegate under circuit breaker protection, returning a static fallback value if execution is blocked or fails.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="circuitBreaker">The circuit breaker instance.</param>
    /// <param name="key">The target service key.</param>
    /// <param name="operation">The asynchronous operation delegate.</param>
    /// <param name="fallbackValue">The static value to return if execution fails or the circuit is open.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns>
    /// The result produced by the operation, or <paramref name="fallbackValue"/> if the operation was not permitted or
    /// failed. An operation that succeeded returns its own result, even when its success could not be recorded.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when any required parameter is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is null, empty, or whitespace.</exception>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this ICircuitBreaker circuitBreaker,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {

        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await circuitBreaker.ExecuteAsync(key, operation, cancellationToken).ConfigureAwait(false);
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
    /// Executes a delegate under circuit breaker protection, invoking an asynchronous fallback factory if execution is blocked or fails.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="circuitBreaker">The circuit breaker instance.</param>
    /// <param name="key">The target service key.</param>
    /// <param name="operation">The asynchronous operation delegate.</param>
    /// <param name="fallbackFactory">The fallback factory delegate receiving the triggering exception.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns>
    /// The result produced by the operation or by the fallback factory. An operation that succeeded returns its own
    /// result, even when its success could not be recorded.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when any required parameter is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is null, empty, or whitespace.</exception>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TResult>(
        this ICircuitBreaker circuitBreaker,
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {

        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await circuitBreaker.ExecuteAsync(key, operation, cancellationToken).ConfigureAwait(false);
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
    /// <param name="circuitBreaker">The strategy protecting the operation.</param>
    /// <param name="key">The resilience key for the operation.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackValue">The value to return on failure.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The operation result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of invoking the fallback.</exception>
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this ICircuitBreaker circuitBreaker,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        TResult fallbackValue,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        try {
            return await circuitBreaker.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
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
    /// <param name="circuitBreaker">The strategy protecting the operation.</param>
    /// <param name="key">The resilience key for the operation.</param>
    /// <param name="state">The state passed to the operation without capturing it.</param>
    /// <param name="operation">The asynchronous operation.</param>
    /// <param name="fallbackFactory">The asynchronous fallback, given the triggering exception.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns>The operation result or the fallback result.</returns>
    /// <exception cref="OperationCanceledException">Caller cancellation is propagated instead of invoking the fallback.</exception>
    [OverloadResolutionPriority(1)]
    public static async ValueTask<TResult> ExecuteWithFallbackAsync<TState, TResult>(
        this ICircuitBreaker circuitBreaker,
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<Exception, CancellationToken, ValueTask<TResult>> fallbackFactory,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(fallbackFactory);

        try {
            return await circuitBreaker.ExecuteAsync(key, state, operation, cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            throw;
        } catch(Exception exception) {
            cancellationToken.ThrowIfCancellationRequested();
            return await fallbackFactory(exception, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async ValueTask<CircuitProbeAdmission> AcquireAsync(
        ICircuitBreaker circuitBreaker, string key, Activity? activity, CancellationToken cancellationToken) {
        CircuitProbeAdmission admission = await CircuitProbeAdmission.AcquireAsync(circuitBreaker, key, cancellationToken)
            .ConfigureAwait(false);
        ResilienceTracing.RecordDecision(activity, admission.Decision);
        return admission;
    }

    private static void EnsureAllowed(CircuitExecutionDecision decision, Activity? activity, string key) {
        if(!decision.IsAllowed) {
            ResilienceTracing.MarkDenied(activity, decision.RetryAfter);
            throw new CircuitBreakerOpenException(key, decision.RetryAfter);
        }
    }

    private static async ValueTask CancelBeforeDispatchAsync(
        CircuitProbeAdmission admission, string key, Activity? activity, CancellationToken cancellationToken) {
        // The delegate has not started. Return only this exact unused probe, even if the caller has cancelled.
        // A dispatched operation follows the existing completion path and never uses this rollback branch.
        try {
            await admission.ReleaseUnusedAsync(key).ConfigureAwait(false);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            // Provider rollback diagnostics may call application logging. Neither can replace caller cancellation.
        }

        try {
            ResilienceTracing.MarkCancelled(activity);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            // Cancellation telemetry is best-effort.
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Records a success; the operation already completed, so a failure to record is traced and not thrown.</summary>
    private static async ValueTask RecordSuccessAsync(ICircuitBreaker circuitBreaker, string key, Activity? activity, CancellationToken cancellationToken) {
        ResilienceTracing.MarkSuccess(activity);

        try {
            await circuitBreaker.OnSuccessAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception bookkeeping) {
            ResilienceTracing.RecordBookkeepingFailure(activity, ResilienceTracing.Outcomes.Success, bookkeeping);
        }
    }

    /// <summary>Records a failure; the operation's own exception is what the caller receives, whatever happens here.</summary>
    private static async ValueTask RecordFailureAsync(
        ICircuitBreaker circuitBreaker, string key, Activity? activity, Exception exception, CancellationToken cancellationToken) {

        ResilienceTracing.MarkFailure(activity, exception);

        try {
            await circuitBreaker.OnFailureAsync(key, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception bookkeeping) {
            ResilienceTracing.RecordBookkeepingFailure(activity, ResilienceTracing.Outcomes.Failure, bookkeeping);
        }
    }
}
