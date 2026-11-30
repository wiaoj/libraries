using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Wiaoj.Resilience.Internal;

internal interface IRetryAdapter<in TResult> {
    int MaxRetryAttempts { get; }
    Activity? StartActivity();
    bool CanRetryException(Exception exception);
    bool ShouldRetryResult(TResult result);
    TimeSpan GetExceptionDelay(int retryAttempt, Exception exception);
    TimeSpan GetResultDelay(int retryAttempt, TResult result);
    ValueTask OnExceptionRetryAsync(Activity? activity, int retryAttempt, TimeSpan delay, Exception exception);
    ValueTask OnResultRetryAsync(Activity? activity, int retryAttempt, TimeSpan delay, TResult result);
    void CleanupFailedResult(TResult result);
    void OnSuccess(Activity? activity, int retryCount);
    void OnExceptionExhausted(Activity? activity, int retryCount, Exception exception);
    void OnResultExhausted(Activity? activity, int retryCount, TResult result);
    void OnHookFailed(Activity? activity, int retryCount, Exception exception);
    void OnCancelled(Activity? activity, int retryCount);
}

internal interface IRetryVoidAdapter {
    int MaxRetryAttempts { get; }
    Activity? StartActivity();
    bool CanRetryException(Exception exception);
    TimeSpan GetExceptionDelay(int retryAttempt, Exception exception);
    ValueTask OnExceptionRetryAsync(Activity? activity, int retryAttempt, TimeSpan delay, Exception exception);
    void OnSuccess(Activity? activity, int retryCount);
    void OnExceptionExhausted(Activity? activity, int retryCount, Exception exception);
    void OnHookFailed(Activity? activity, int retryCount, Exception exception);
    void OnCancelled(Activity? activity, int retryCount);
}

internal static class RetryEngine {
    public static async ValueTask<TResult> ExecuteAsync<TState, TResult, TAdapter>(
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        TAdapter adapter,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
        where TAdapter : IRetryAdapter<TResult> {
        cancellationToken.ThrowIfCancellationRequested();

        using Activity? activity = adapter.StartActivity();
        int retryCount = 0;

        while(true) {
            TResult result = default!;
            Exception? caughtException = null;

            try {
                result = await operation(state, cancellationToken).ConfigureAwait(false);
            } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                adapter.OnCancelled(activity, retryCount);
                throw;
            } catch(Exception exception) {
                caughtException = exception;
            }

            if(caughtException is null) {
                if(!adapter.ShouldRetryResult(result)) {
                    adapter.OnSuccess(activity, retryCount);
                    return result;
                }

                if(retryCount >= adapter.MaxRetryAttempts) {
                    adapter.OnResultExhausted(activity, retryCount, result);
                    return result;
                }

                retryCount++;
                TimeSpan delay = adapter.GetResultDelay(retryCount, result);

                try {
                    try {
                        await adapter.OnResultRetryAsync(activity, retryCount, delay, result).ConfigureAwait(false);
                    } finally {
                        adapter.CleanupFailedResult(result);
                    }

                    if(delay > TimeSpan.Zero) {
                        await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    adapter.OnCancelled(activity, retryCount);
                    throw;
                } catch(Exception hookException) {
                    adapter.OnHookFailed(activity, retryCount, hookException);
                    throw;
                }
            } else {
                if(retryCount >= adapter.MaxRetryAttempts || !adapter.CanRetryException(caughtException)) {
                    adapter.OnExceptionExhausted(activity, retryCount, caughtException);
                    ExceptionDispatchInfo.Throw(caughtException);
                }

                retryCount++;
                TimeSpan delay = adapter.GetExceptionDelay(retryCount, caughtException);

                try {
                    await adapter.OnExceptionRetryAsync(activity, retryCount, delay, caughtException).ConfigureAwait(false);

                    if(delay > TimeSpan.Zero) {
                        await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    adapter.OnCancelled(activity, retryCount);
                    throw;
                } catch(Exception hookException) {
                    adapter.OnHookFailed(activity, retryCount, hookException);
                    throw;
                }
            }
        }
    }

    public static async ValueTask ExecuteAsync<TState, TAdapter>(
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        TAdapter adapter,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
        where TAdapter : IRetryVoidAdapter {
        cancellationToken.ThrowIfCancellationRequested();

        using Activity? activity = adapter.StartActivity();
        int retryCount = 0;

        while(true) {
            Exception? caughtException = null;

            try {
                await operation(state, cancellationToken).ConfigureAwait(false);
            } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                adapter.OnCancelled(activity, retryCount);
                throw;
            } catch(Exception exception) {
                caughtException = exception;
            }

            if(caughtException is null) {
                adapter.OnSuccess(activity, retryCount);
                return;
            }

            if(retryCount >= adapter.MaxRetryAttempts || !adapter.CanRetryException(caughtException)) {
                adapter.OnExceptionExhausted(activity, retryCount, caughtException);
                ExceptionDispatchInfo.Throw(caughtException);
            }

            retryCount++;
            TimeSpan delay = adapter.GetExceptionDelay(retryCount, caughtException);

            try {
                await adapter.OnExceptionRetryAsync(activity, retryCount, delay, caughtException).ConfigureAwait(false);

                if(delay > TimeSpan.Zero) {
                    await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                }
            } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                adapter.OnCancelled(activity, retryCount);
                throw;
            } catch(Exception hookException) {
                adapter.OnHookFailed(activity, retryCount, hookException);
                throw;
            }
        }
    }
}