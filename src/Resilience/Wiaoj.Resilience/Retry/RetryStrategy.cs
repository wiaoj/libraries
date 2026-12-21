using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using Wiaoj.Resilience.Diagnostics;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Implements a configurable retry strategy supporting constant, linear, and exponential backoff with optional jitter.
/// </summary>
public sealed class RetryStrategy : IRetryStrategy {
    private readonly RetryOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RetryStrategy> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryStrategy"/> class.
    /// </summary>
    /// <param name="options">The retry settings. A strategy takes a validated copy of the options.</param>
    public RetryStrategy(RetryOptions options)
        : this(options, TimeProvider.System, NullLogger<RetryStrategy>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryStrategy"/> class with a custom time provider.
    /// </summary>
    /// <param name="options">The retry settings. A strategy takes a validated copy of the options.</param>
    /// <param name="timeProvider">The clock used for retry delays.</param>
    public RetryStrategy(RetryOptions options, TimeProvider timeProvider)
        : this(options, timeProvider, NullLogger<RetryStrategy>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryStrategy"/> class with all dependencies.
    /// </summary>
    /// <param name="options">The retry settings. A strategy takes a validated copy of the options.</param>
    /// <param name="timeProvider">The clock used for retry delays.</param>
    /// <param name="logger">The logger used for retry diagnostics.</param>
    public RetryStrategy(
        RetryOptions options,
        TimeProvider timeProvider,
        ILogger<RetryStrategy> logger) {
        Preca.ThrowIfNull(options);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        options.Validate();
        this._options = options.DeepClone();
        this._timeProvider = timeProvider;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        return this.ExecuteAsync(key, operation, DirectInvoker<TResult>.Invoke, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        RetryAdapter<TResult> adapter = new(this._options, this._logger, key, shouldRetryResult: null);
        return RetryEngine.ExecuteAsync<TState, TResult, RetryAdapter<TResult>>(
            state,
            operation,
            adapter,
            this._timeProvider,
            cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(shouldRetryResult);

        return this.ExecuteAsync(key, operation, DirectInvoker<TResult>.Invoke, shouldRetryResult, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);
        Preca.ThrowIfNull(shouldRetryResult);

        RetryAdapter<TResult> adapter = new(this._options, this._logger, key, shouldRetryResult);
        return RetryEngine.ExecuteAsync<TState, TResult, RetryAdapter<TResult>>(
            state,
            operation,
            adapter,
            this._timeProvider,
            cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        return this.ExecuteAsync(key, operation, DirectVoidInvoker.Invoke, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(operation);

        RetryVoidAdapter adapter = new(this._options, this._logger, key);
        return RetryEngine.ExecuteAsync<TState, RetryVoidAdapter>(
            state,
            operation,
            adapter,
            this._timeProvider,
            cancellationToken);
    }

    private static class DirectInvoker<TResult> {
        public static readonly Func<Func<CancellationToken, ValueTask<TResult>>, CancellationToken, ValueTask<TResult>> Invoke =
            static (op, ct) => op(ct);
    }

    private static class DirectVoidInvoker {
        public static readonly Func<Func<CancellationToken, ValueTask>, CancellationToken, ValueTask> Invoke =
            static (op, ct) => op(ct);
    }

    private static bool CanRetry(RetryOptions options, Exception exception) {
        if(exception is ArgumentException) {
            return false;
        }

        if(!options.RetryOnCircuitOpen && exception is CircuitBreakerOpenException) {
            return false;
        }

        return options.ShouldRetry is null || options.ShouldRetry(exception);
    }

    private readonly struct RetryAdapter<TResult>(
        RetryOptions options,
        ILogger logger,
        string key,
        Func<TResult, bool>? shouldRetryResult) : IRetryAdapter<TResult> {
        public int MaxRetryAttempts => options.MaxRetryAttempts;
        public IRetryBudget? Budget => options.EffectiveBudget;

        public Activity? StartActivity() {
            return RetryTracing.StartExecution(key, options.MaxRetryAttempts);
        }

        public bool CanRetryException(Exception exception) {
            return CanRetry(options, exception);
        }

        public bool ShouldRetryResult(TResult result) {
            return shouldRetryResult is not null && shouldRetryResult(result);
        }

        public TimeSpan GetExceptionDelay(int retryAttempt, Exception exception) {
            return RetryDelayCalculator.Calculate(options, retryAttempt);
        }

        public TimeSpan GetResultDelay(int retryAttempt, TResult result) {
            return RetryDelayCalculator.Calculate(options, retryAttempt);
        }

        public async ValueTask<RetryAttemptContext> OnExceptionRetryAsync(Activity? activity, int retryAttempt, TimeSpan delay, Exception exception) {
            RetryAttemptContext context = new(key, retryAttempt, options.MaxRetryAttempts, delay, exception);
            if(options.OnRetry is not null)
                await options.OnRetry(context).ConfigureAwait(false);
            return context;
        }

        public async ValueTask<RetryAttemptContext> OnResultRetryAsync(Activity? activity, int retryAttempt, TimeSpan delay, TResult result) {
            RetryAttemptContext context = new(key, retryAttempt, options.MaxRetryAttempts, delay, result, exception: null);
            if(options.OnRetry is not null)
                await options.OnRetry(context).ConfigureAwait(false);
            return context;
        }

        public void RecordExceptionAttempt(Activity? activity, RetryAttemptContext context) {
            RetryDiagnostics.RecordExceptionAttempt(logger, context, context.Exception!);
            RetryTracing.RecordAttempt(activity, context);
        }

        public void RecordResultAttempt(Activity? activity, RetryAttemptContext context) {
            RetryDiagnostics.RecordResultAttempt(logger, context);
            RetryTracing.RecordAttempt(activity, context);
        }

        public void CleanupFailedResult(TResult result) { }

        public void OnSuccess(Activity? activity, int retryCount) {
            if(retryCount > 0) {
                RetryDiagnostics.RecordRecovered(logger, key, retryCount);
            }

            RetryTracing.MarkSuccess(activity, retryCount);
        }

        public void OnExceptionExhausted(Activity? activity, int retryCount, Exception exception) {
            if(retryCount > 0) {
                RetryDiagnostics.RecordExceptionExhausted(logger, key, retryCount, exception);
            }

            RetryTracing.MarkFailure(activity, exception, retryCount);
        }

        public void OnResultExhausted(Activity? activity, int retryCount, TResult result) {
            if(retryCount > 0) {
                RetryDiagnostics.RecordResultExhausted(logger, key, retryCount);
            }

            RetryTracing.MarkResultFailure(activity, retryCount);
        }

        public void OnHookFailed(Activity? activity, int retryCount, Exception exception) {
            RetryTracing.MarkFailure(activity, exception, retryCount);
        }

        public void OnCancelled(Activity? activity, int retryCount) {
            RetryTracing.MarkCancelled(activity, retryCount);
        }
    }

    private readonly struct RetryVoidAdapter(
        RetryOptions options,
        ILogger logger,
        string key) : IRetryVoidAdapter {
        public int MaxRetryAttempts => options.MaxRetryAttempts;
        public IRetryBudget? Budget => options.EffectiveBudget;

        public Activity? StartActivity() {
            return RetryTracing.StartExecution(key, options.MaxRetryAttempts);
        }

        public bool CanRetryException(Exception exception) {
            return CanRetry(options, exception);
        }

        public TimeSpan GetExceptionDelay(int retryAttempt, Exception exception) {
            return RetryDelayCalculator.Calculate(options, retryAttempt);
        }

        public async ValueTask<RetryAttemptContext> OnExceptionRetryAsync(Activity? activity, int retryAttempt, TimeSpan delay, Exception exception) {
            RetryAttemptContext context = new(key, retryAttempt, options.MaxRetryAttempts, delay, exception);
            if(options.OnRetry is not null)
                await options.OnRetry(context).ConfigureAwait(false);
            return context;
        }

        public void RecordExceptionAttempt(Activity? activity, RetryAttemptContext context) {
            RetryDiagnostics.RecordExceptionAttempt(logger, context, context.Exception!);
            RetryTracing.RecordAttempt(activity, context);
        }

        public void OnSuccess(Activity? activity, int retryCount) {
            if(retryCount > 0) {
                RetryDiagnostics.RecordRecovered(logger, key, retryCount);
            }

            RetryTracing.MarkSuccess(activity, retryCount);
        }

        public void OnExceptionExhausted(Activity? activity, int retryCount, Exception exception) {
            if(retryCount > 0) {
                RetryDiagnostics.RecordExceptionExhausted(logger, key, retryCount, exception);
            }

            RetryTracing.MarkFailure(activity, exception, retryCount);
        }

        public void OnHookFailed(Activity? activity, int retryCount, Exception exception) {
            RetryTracing.MarkFailure(activity, exception, retryCount);
        }

        public void OnCancelled(Activity? activity, int retryCount) {
            RetryTracing.MarkCancelled(activity, retryCount);
        }
    }
}