using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Wiaoj.Resilience.Http.Diagnostics;

namespace Wiaoj.Resilience.Http.Internal;

internal sealed class HttpResiliencePipelineBuilder : IHttpResiliencePipelineBuilder {
    private readonly List<Func<HttpPipelineDelegate, HttpPipelineDelegate>> _middlewares = [];
    private int _retryOwnerCount;

    public string PipelineName { get; }
    public string Key { get; }
    public IServiceProvider ServiceProvider { get; }

    public HttpResiliencePipelineBuilder(string pipelineName, string key, IServiceProvider serviceProvider) {
        Preca.ThrowIfNullOrWhiteSpace(pipelineName);
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfNull(serviceProvider);

        this.PipelineName = pipelineName;
        this.Key = key;
        this.ServiceProvider = serviceProvider;
    }

    public IHttpResiliencePipelineBuilder AddTimeout(TimeSpan timeout) {
        Preca.ThrowIfNegativeOrZero(timeout);

        TimeProvider timeProvider = this.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
        ILogger<FixedTimeoutStrategy> logger = this.ServiceProvider.GetService<ILogger<FixedTimeoutStrategy>>()
            ?? NullLogger<FixedTimeoutStrategy>.Instance;

        FixedTimeoutStrategy strategy = new(timeout, timeProvider, logger);
        return this.AddTimeout(strategy);
    }

    public IHttpResiliencePipelineBuilder AddTimeout(ITimeoutStrategy timeoutStrategy) {
        Preca.ThrowIfNull(timeoutStrategy);

        this._middlewares.Add(next => (request, ct) => timeoutStrategy.ExecuteAsync(this.Key, (Next: next, Request: request),
            static (state, innerCt) => state.Next(state.Request, innerCt), ct));
        return this;
    }

    public IHttpResiliencePipelineBuilder AddTimeout(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);

        ITimeoutStrategy strategy = this.ServiceProvider.GetRequiredService<ITimeoutStrategyFactory>().Create(policyName);
        return this.AddTimeout(strategy);
    }

    public IHttpResiliencePipelineBuilder AddTimeout<TPolicy>() where TPolicy : notnull {
        ITimeoutStrategy strategy = this.ServiceProvider.GetRequiredService<ITimeoutStrategy<TPolicy>>();
        return this.AddTimeout(strategy);
    }

    public IHttpResiliencePipelineBuilder AddRetry() {
        return this.AddRetry(new HttpRetryOptions());
    }

    public IHttpResiliencePipelineBuilder AddRetry(Action<HttpRetryOptions> configure) {
        Preca.ThrowIfNull(configure);

        HttpRetryOptions options = new();
        configure(options);
        return this.AddRetry(options);
    }

    public IHttpResiliencePipelineBuilder AddRetry(HttpRetryOptions options) {
        Preca.ThrowIfNull(options);
        options.Validate();

        HttpRetryOptions clonedOptions = options.DeepClone();
        if(clonedOptions.MaxRetryAttempts > 0) {
            this._retryOwnerCount++;
        }
        TimeProvider timeProvider = this.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
        ILogger logger = this.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("Wiaoj.Resilience.HttpRetry")
            ?? NullLogger.Instance;

        this._middlewares.Add(next => (request, ct) =>
            ExecuteHttpRetryAsync(next, request, this.PipelineName, this.Key, clonedOptions, timeProvider, logger, ct));
        return this;
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(ICircuitBreaker circuitBreaker) {
        return this.AddCircuitBreakerCore(circuitBreaker, new HttpCircuitBreakerOptions());
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(ICircuitBreaker circuitBreaker, Action<HttpCircuitBreakerOptions> configure) {
        Preca.ThrowIfNull(configure);
        HttpCircuitBreakerOptions options = new();
        configure(options);
        options.Validate();
        return this.AddCircuitBreakerCore(circuitBreaker, options);
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker() {
        return this.AddCircuitBreakerCore(
            this.ServiceProvider.GetRequiredService<ICircuitBreakerFactory>().Create(),
            new HttpCircuitBreakerOptions());
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(Action<HttpCircuitBreakerOptions> configure) {
        Preca.ThrowIfNull(configure);
        HttpCircuitBreakerOptions options = new();
        configure(options);
        options.Validate();

        return this.AddCircuitBreakerCore(
            this.ServiceProvider.GetRequiredService<ICircuitBreakerFactory>().Create(),
            options);
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(Func<HttpResponseMessage, bool> isFailureResponse) {
        Preca.ThrowIfNull(isFailureResponse);
        return this.AddCircuitBreaker(o => o.IsFailureResponse = isFailureResponse);
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(string policyName) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        return this.AddCircuitBreakerCore(
            this.ServiceProvider.GetRequiredService<ICircuitBreakerFactory>().Create(policyName),
            new HttpCircuitBreakerOptions());
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(string policyName, Action<HttpCircuitBreakerOptions> configure) {
        Preca.ThrowIfNullOrWhiteSpace(policyName);
        Preca.ThrowIfNull(configure);

        HttpCircuitBreakerOptions options = new();
        configure(options);
        options.Validate();

        return this.AddCircuitBreakerCore(
            this.ServiceProvider.GetRequiredService<ICircuitBreakerFactory>().Create(policyName),
            options);
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker(string policyName, Func<HttpResponseMessage, bool> isFailureResponse) {
        Preca.ThrowIfNull(isFailureResponse);
        return this.AddCircuitBreaker(policyName, o => o.IsFailureResponse = isFailureResponse);
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker<TPolicy>() where TPolicy : notnull {
        return this.AddCircuitBreakerCore(
            this.ServiceProvider.GetRequiredService<ICircuitBreaker<TPolicy>>(),
            new HttpCircuitBreakerOptions());
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker<TPolicy>(Action<HttpCircuitBreakerOptions> configure) where TPolicy : notnull {
        Preca.ThrowIfNull(configure);

        HttpCircuitBreakerOptions options = new();
        configure(options);
        options.Validate();

        return this.AddCircuitBreakerCore(
            this.ServiceProvider.GetRequiredService<ICircuitBreaker<TPolicy>>(),
            options);
    }

    public IHttpResiliencePipelineBuilder AddCircuitBreaker<TPolicy>(Func<HttpResponseMessage, bool> isFailureResponse) where TPolicy : notnull {
        Preca.ThrowIfNull(isFailureResponse);
        return this.AddCircuitBreaker<TPolicy>(o => o.IsFailureResponse = isFailureResponse);
    }

    internal DelegatingHandler BuildHandler() {
        return new HttpResilienceDelegatingHandler(this._middlewares, this._retryOwnerCount);
    }

    private HttpResiliencePipelineBuilder AddCircuitBreakerCore(ICircuitBreaker breaker, HttpCircuitBreakerOptions options) {
        Preca.ThrowIfNull(breaker);
        options.Validate();

        Func<HttpResponseMessage, bool> isFailureResponse = options.IsFailureResponse;
        TimeSpan bookkeepingTimeout = options.BookkeepingTimeout;
        TimeProvider timeProvider = this.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;

        this._middlewares.Add(next => async (request, ct) => {
            CircuitExecutionDecision decision = await breaker.TryAcquireAsync(this.Key, ct).ConfigureAwait(false);
            if(!decision.IsAllowed) {
                throw new CircuitBreakerOpenException(this.Key, decision.RetryAfter);
            }

            HttpResponseMessage response;
            try {
                response = await next(request, ct).ConfigureAwait(false);
            } catch(OperationCanceledException) when(ct.IsCancellationRequested) {
                throw;
            } catch {
                await RecordFailureSafeAsync(breaker, this.Key, bookkeepingTimeout, timeProvider).ConfigureAwait(false);
                throw;
            }

            try {
                if(isFailureResponse(response)) {
                    await RecordFailureSafeAsync(breaker, this.Key, bookkeepingTimeout, timeProvider).ConfigureAwait(false);
                } else {
                    await RecordSuccessSafeAsync(breaker, this.Key, bookkeepingTimeout, timeProvider).ConfigureAwait(false);
                }

                return response;
            } catch {
                response.Dispose();
                throw;
            }
        });

        return this;
    }

    private static async ValueTask RecordFailureSafeAsync(
        ICircuitBreaker breaker,
        string key,
        TimeSpan timeout,
        TimeProvider timeProvider) {
        try {
            if(timeout == Timeout.InfiniteTimeSpan) {
                await breaker.OnFailureAsync(key, CancellationToken.None).ConfigureAwait(false);
            } else {
                using CancellationTokenSource cts = new(timeout, timeProvider);
                await breaker.OnFailureAsync(key, cts.Token).ConfigureAwait(false);
            }
        } catch {
            // Preserve the caller's operation outcome if circuit bookkeeping fails or times out.
        }
    }

    private static async ValueTask RecordSuccessSafeAsync(
        ICircuitBreaker breaker,
        string key,
        TimeSpan timeout,
        TimeProvider timeProvider) {
        try {
            if(timeout == Timeout.InfiniteTimeSpan) {
                await breaker.OnSuccessAsync(key, CancellationToken.None).ConfigureAwait(false);
            } else {
                using CancellationTokenSource cts = new(timeout, timeProvider);
                await breaker.OnSuccessAsync(key, cts.Token).ConfigureAwait(false);
            }
        } catch {
            // Preserve the HTTP response if circuit bookkeeping fails or times out.
        }
    }

    private static async ValueTask<HttpResponseMessage> ExecuteHttpRetryAsync(
        HttpPipelineDelegate next,
        HttpRequestMessage request,
        string pipelineName,
        string key,
        HttpRetryOptions options,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        bool requestAllowed = options.ShouldRetryRequest?.Invoke(request) ?? HttpRetryOptions.IsDefaultRetryMethod(request);
        bool needsBuffering = RequiresBuffering(request.Content);

        if(!requestAllowed || options.MaxRetryAttempts == 0 || (!options.BufferRequestContent && needsBuffering)) {
            return await next(request, cancellationToken).ConfigureAwait(false);
        }

        if(needsBuffering && options.BufferRequestContent) {
            await request.Content!.LoadIntoBufferAsync(options.MaxBufferSize, cancellationToken).ConfigureAwait(false);
        }

        string target = FormatTarget(request);
        using Activity? activity = HttpResilienceTracing.StartExecution(pipelineName, key, options.MaxRetryAttempts);
        int retryCount = 0;
        IRetryBudget? budget = options.EffectiveBudget;

        while(true) {
            HttpResponseMessage? response = null;
            Exception? caughtException = null;

            try {
                cancellationToken.ThrowIfCancellationRequested();
                response = await next(request, cancellationToken).ConfigureAwait(false);
            } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                HttpResilienceTracing.MarkCancelled(activity, retryCount);
                throw;
            } catch(Exception exception) {
                caughtException = exception;
            }

            if(caughtException is null) {
                HttpResponseMessage current = response!;
                bool returnToCaller = false;
                try {
                    TimeSpan delay;
                    try {
                        if(!ShouldRetryResponseCore(options, current)) {
                            if(retryCount > 0) {
                                HttpResilienceDiagnostics.RecordRecovered(logger, pipelineName, target, key, retryCount);
                            }

                            HttpResilienceTracing.MarkSuccess(activity, retryCount);
                            returnToCaller = true;
                            return current;
                        }

                        if(retryCount >= options.MaxRetryAttempts ||
                            !HttpRetryDelayCalculator.TryCalculateResponseDelay(options, retryCount + 1, current, timeProvider, out delay)) {
                            if(retryCount > 0) {
                                HttpResilienceDiagnostics.RecordResponseExhausted(logger, pipelineName, target, key, (int)current.StatusCode, retryCount);
                            }

                            HttpResilienceTracing.MarkHttpFailure(activity, current.StatusCode, retryCount);
                            returnToCaller = true;
                            return current;
                        }

                        HttpRetryAttemptContext context = new(key, retryCount + 1, options.MaxRetryAttempts, delay, request, current, null);
                        if(budget is null) {
                            retryCount++;
                            HttpResilienceDiagnostics.RecordResponseAttempt(logger, pipelineName, target, context, (int)current.StatusCode);
                            HttpResilienceTracing.RecordAttempt(activity, context);
                        }

                        if(options.OnRetry is not null) {
                            await options.OnRetry(context).ConfigureAwait(false);
                        }

                        if(budget is not null) {
                            BudgetAdmission admission = await WaitAndAuthorizeRetryAsync(budget, delay, timeProvider, cancellationToken).ConfigureAwait(false);
                            if(admission is not BudgetAdmission.Allowed) {
                                HttpResilienceTracing.RecordBudgetSuppressed(activity, admission is BudgetAdmission.Error);
                                HttpResilienceTracing.MarkHttpFailure(activity, current.StatusCode, retryCount);
                                returnToCaller = true;
                                return current;
                            }

                            retryCount++;
                            HttpResilienceDiagnostics.RecordResponseAttempt(logger, pipelineName, target, context, (int)current.StatusCode);
                            HttpResilienceTracing.RecordAttempt(activity, context);
                        }
                    } finally {
                        if(!returnToCaller) {
                            current.Dispose();
                        }
                    }

                    if(budget is null) {
                        await WaitForRetryAsync(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                    }
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    HttpResilienceTracing.MarkCancelled(activity, retryCount);
                    throw;
                } catch(Exception exception) {
                    HttpResilienceTracing.MarkFailure(activity, exception, retryCount);
                    throw;
                }
            } else {
                if(retryCount >= options.MaxRetryAttempts || !CanRetryExceptionCore(options, caughtException)) {
                    if(retryCount > 0) {
                        HttpResilienceDiagnostics.RecordExceptionExhausted(logger, pipelineName, target, key, retryCount, caughtException);
                    }

                    HttpResilienceTracing.MarkFailure(activity, caughtException, retryCount);
                    ExceptionDispatchInfo.Throw(caughtException);
                }

                TimeSpan delay = HttpRetryDelayCalculator.CalculateBackoff(options, retryCount + 1);

                try {
                    HttpRetryAttemptContext context = new(key, retryCount + 1, options.MaxRetryAttempts, delay, request, null, caughtException);
                    if(budget is null) {
                        retryCount++;
                        HttpResilienceDiagnostics.RecordExceptionAttempt(logger, pipelineName, target, context, caughtException);
                        HttpResilienceTracing.RecordAttempt(activity, context);
                    }

                    if(options.OnRetry is not null) {
                        await options.OnRetry(context).ConfigureAwait(false);
                    }

                    if(budget is null) {
                        await WaitForRetryAsync(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                    } else {
                        BudgetAdmission admission = await WaitAndAuthorizeRetryAsync(budget, delay, timeProvider, cancellationToken).ConfigureAwait(false);
                        if(admission is not BudgetAdmission.Allowed) {
                            HttpResilienceTracing.RecordBudgetSuppressed(activity, admission is BudgetAdmission.Error);
                            ExceptionDispatchInfo.Throw(caughtException);
                        }

                        retryCount++;
                        HttpResilienceDiagnostics.RecordExceptionAttempt(logger, pipelineName, target, context, caughtException);
                        HttpResilienceTracing.RecordAttempt(activity, context);
                    }
                } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
                    HttpResilienceTracing.MarkCancelled(activity, retryCount);
                    throw;
                } catch(Exception hookException) {
                    HttpResilienceTracing.MarkFailure(activity, hookException, retryCount);
                    throw;
                }
            }
        }
    }

    private static async ValueTask WaitForRetryAsync(TimeSpan delay, TimeProvider timeProvider, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if(delay > TimeSpan.Zero) {
            await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async ValueTask<BudgetAdmission> WaitAndAuthorizeRetryAsync(
        IRetryBudget budget, TimeSpan delay, TimeProvider timeProvider, CancellationToken cancellationToken) {
        await WaitForRetryAsync(delay, timeProvider, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        bool admitted;
        try {
            admitted = await budget.TrySpendAsync(cancellationToken).ConfigureAwait(false);
        } catch(Exception error) when(error is not (OutOfMemoryException or AccessViolationException)) {
            // A write whose outcome is not confirmed cannot authorize an extra request.
            cancellationToken.ThrowIfCancellationRequested();
            return BudgetAdmission.Error;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return admitted ? BudgetAdmission.Allowed : BudgetAdmission.NotAdmitted;
    }

    private enum BudgetAdmission {
        Allowed,
        NotAdmitted,
        Error
    }

    private static bool RequiresBuffering(HttpContent? content) {
        if(content is null or ByteArrayContent or ReadOnlyMemoryContent) {
            return false;
        }

        if(content is MultipartContent multipart) {
            foreach(HttpContent part in multipart) {
                if(RequiresBuffering(part)) {
                    return true;
                }
            }

            return false;
        }

        return true;
    }

    private static bool CanRetryExceptionCore(HttpRetryOptions options, Exception exception) {
        if(exception is ArgumentException) {
            return false;
        }

        if(!options.RetryOnCircuitOpen && exception is CircuitBreakerOpenException) {
            return false;
        }

        return options.ShouldRetryException is not null
            ? options.ShouldRetryException(exception)
            : HttpRetryOptions.IsDefaultTransientException(exception);
    }

    private static bool ShouldRetryResponseCore(HttpRetryOptions options, HttpResponseMessage response) {
        return options.ShouldRetryResponse is not null
            ? options.ShouldRetryResponse(response)
            : HttpRetryOptions.IsDefaultTransientResponse(response);
    }

    private static string FormatTarget(HttpRequestMessage request) {
        string path = request.RequestUri is { } uri
            ? (uri.IsAbsoluteUri ? uri.AbsolutePath : uri.OriginalString.Split('?')[0])
            : "/";
        return $"{request.Method.Method} {path}";
    }
}
