using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace Wiaoj.Resilience.Internal;

internal interface IRetryAdapter<in TResult> {
    int MaxRetryAttempts { get; }
    IRetryBudget? Budget => null;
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
    IRetryBudget? Budget => null;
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
        IRetryBudget? budget = adapter.Budget;

        while(true) {
            TResult result = default!;
            Exception? caughtException = null;

            try {
                cancellationToken.ThrowIfCancellationRequested();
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

                int retryAttempt = retryCount + 1;
                TimeSpan delay = adapter.GetResultDelay(retryAttempt, result);
                bool preserveResult = false;

                try {
                    try {
                        await adapter.OnResultRetryAsync(activity, retryAttempt, delay, result).ConfigureAwait(false);
                    } finally {
                        if(budget is null) {
                            adapter.CleanupFailedResult(result);
                        }
                    }

                    if(delay > TimeSpan.Zero) {
                        await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                    if(budget is not null && !await TrySpendAsync(budget, cancellationToken).ConfigureAwait(false)) {
                        preserveResult = true;
                        adapter.OnResultExhausted(activity, retryCount, result);
                        return result;
                    }
                    retryCount = retryAttempt;
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    adapter.OnCancelled(activity, budget is null ? retryAttempt : retryCount);
                    throw;
                } catch(Exception hookException) {
                    adapter.OnHookFailed(activity, budget is null ? retryAttempt : retryCount, hookException);
                    throw;
                } finally {
                    if(budget is not null && !preserveResult) {
                        adapter.CleanupFailedResult(result);
                    }
                }
            } else {
                if(retryCount >= adapter.MaxRetryAttempts || !adapter.CanRetryException(caughtException)) {
                    adapter.OnExceptionExhausted(activity, retryCount, caughtException);
                    ExceptionDispatchInfo.Throw(caughtException);
                }

                int retryAttempt = retryCount + 1;
                TimeSpan delay = adapter.GetExceptionDelay(retryAttempt, caughtException);
                bool allowed;

                try {
                    await adapter.OnExceptionRetryAsync(activity, retryAttempt, delay, caughtException).ConfigureAwait(false);

                    if(delay > TimeSpan.Zero) {
                        await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                    allowed = budget is null || await TrySpendAsync(budget, cancellationToken).ConfigureAwait(false);
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    adapter.OnCancelled(activity, budget is null ? retryAttempt : retryCount);
                    throw;
                } catch(Exception hookException) {
                    adapter.OnHookFailed(activity, budget is null ? retryAttempt : retryCount, hookException);
                    throw;
                }

                if(!allowed) {
                    adapter.OnExceptionExhausted(activity, retryCount, caughtException);
                    ExceptionDispatchInfo.Throw(caughtException);
                }
                retryCount = retryAttempt;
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
        IRetryBudget? budget = adapter.Budget;

        while(true) {
            Exception? caughtException = null;

            try {
                cancellationToken.ThrowIfCancellationRequested();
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

            int retryAttempt = retryCount + 1;
            TimeSpan delay = adapter.GetExceptionDelay(retryAttempt, caughtException);
            bool allowed;

            try {
                await adapter.OnExceptionRetryAsync(activity, retryAttempt, delay, caughtException).ConfigureAwait(false);

                if(delay > TimeSpan.Zero) {
                    await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                }
                allowed = budget is null || await TrySpendAsync(budget, cancellationToken).ConfigureAwait(false);
            } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                adapter.OnCancelled(activity, budget is null ? retryAttempt : retryCount);
                throw;
            } catch(Exception hookException) {
                adapter.OnHookFailed(activity, budget is null ? retryAttempt : retryCount, hookException);
                throw;
            }

            if(!allowed) {
                adapter.OnExceptionExhausted(activity, retryCount, caughtException);
                ExceptionDispatchInfo.Throw(caughtException);
            }
            retryCount = retryAttempt;
        }
    }

    private static async ValueTask<bool> TrySpendAsync(IRetryBudget budget, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        bool allowed = await budget.TrySpendAsync(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return allowed;
    }
}
