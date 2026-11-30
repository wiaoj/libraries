using System.Runtime.CompilerServices;
using Wiaoj.Extensions;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience;

/// <summary>
/// Fluent builder for constructing standalone <see cref="IRetryStrategy"/> instances without dependency injection.
/// </summary>
public sealed class RetryPolicyBuilder {
    private readonly RetryOptions _options = new();
    private readonly List<Func<Exception, bool>> _predicates = [];

    internal RetryPolicyBuilder() { }

    /// <summary>
    /// Adds an additional exception type <typeparamref name="TException"/> to retry.
    /// </summary>
    /// <typeparam name="TException">The exception type to retry.</typeparam>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder Or<TException>() where TException : Exception {
        this._predicates.Add(static ex => ex is TException);
        return this;
    }

    /// <summary>
    /// Adds an additional exception predicate to match retryable failures.
    /// </summary>
    /// <param name="predicate">Predicate returning <see langword="true"/> when the exception should be retried.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder OrWhen(Func<Exception, bool> predicate) {
        Preca.ThrowIfNull(predicate);
        this._predicates.Add(predicate);
        return this;
    }

    /// <summary>
    /// Sets the maximum number of retry attempts.
    /// </summary>
    /// <param name="maxRetryAttempts">The maximum number of retry attempts.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder MaxAttempts(int maxRetryAttempts) {
        Preca.ThrowIfLessThan(maxRetryAttempts, 0);
        this._options.MaxRetryAttempts = maxRetryAttempts;
        return this;
    }

    /// <summary>
    /// Configures a constant delay between retry attempts.
    /// </summary>
    /// <param name="delay">The constant delay duration.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder ConstantBackoff(TimeSpan delay) {
        Preca.ThrowIfNegative(delay);
        this._options.BackoffType = RetryBackoffType.Constant;
        this._options.Delay = delay;
        this._options.MaxDelay = delay;
        return this;
    }

    /// <summary>
    /// Configures a linearly increasing delay between retry attempts.
    /// </summary>
    /// <param name="delay">The base delay multiplied by each attempt number.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder LinearBackoff(TimeSpan delay) {
        TimeSpan maxDelay = delay > this._options.MaxDelay ? delay : this._options.MaxDelay;
        return this.LinearBackoff(delay, maxDelay);
    }

    /// <summary>
    /// Configures a capped linearly increasing delay between retry attempts.
    /// </summary>
    /// <param name="delay">The base delay multiplied by each attempt number.</param>
    /// <param name="maxDelay">The upper bound on computed retry delays.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder LinearBackoff(TimeSpan delay, TimeSpan maxDelay) {
        Preca.ThrowIfNegative(delay);
        Preca.ThrowIfNegative(maxDelay);
        this._options.BackoffType = RetryBackoffType.Linear;
        this._options.Delay = delay;
        this._options.MaxDelay = maxDelay;
        return this;
    }

    /// <summary>
    /// Configures an exponentially increasing delay between retry attempts.
    /// </summary>
    /// <param name="delay">The initial delay before the first retry.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder ExponentialBackoff(TimeSpan delay) {
        TimeSpan maxDelay = delay > this._options.MaxDelay ? delay : this._options.MaxDelay;
        return this.ExponentialBackoff(delay, maxDelay);
    }

    /// <summary>
    /// Configures a capped exponentially increasing delay between retry attempts.
    /// </summary>
    /// <param name="delay">The initial delay before the first retry.</param>
    /// <param name="maxDelay">The upper bound on computed retry delays.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder ExponentialBackoff(TimeSpan delay, TimeSpan maxDelay) {
        Preca.ThrowIfNegative(delay);
        Preca.ThrowIfNegative(maxDelay);
        this._options.BackoffType = RetryBackoffType.Exponential;
        this._options.Delay = delay;
        this._options.MaxDelay = maxDelay;
        return this;
    }

    /// <summary>Enables default medium jitter (<see cref="Wiaoj.Extensions.Jitter.Medium"/>) on retry delays.</summary>
    /// <returns>The builder for further configuration.</returns>
    public RetryPolicyBuilder WithJitter() {
        this._options.Jitter = Jitter.Medium;
        return this;
    }

    /// <summary>Configures a custom jitter ratio applied to retry delays.</summary>
    /// <param name="jitter">The jitter ratio; zero disables randomization.</param>
    /// <returns>The builder for further configuration.</returns>
    public RetryPolicyBuilder WithJitter(Percentage jitter) {
        this._options.Jitter = jitter;
        return this;
    }

    /// <summary>Disables randomized jitter on retry delays.</summary>
    /// <returns>The builder for further configuration.</returns>
    public RetryPolicyBuilder WithoutJitter() {
        this._options.Jitter = Percentage.Zero;
        return this;
    }

    /// <summary>Allows retrying when a <see cref="CircuitBreakerOpenException"/> is thrown.</summary>
    /// <returns>The builder for further configuration.</returns>
    public RetryPolicyBuilder RetryOnCircuitOpen() {
        this._options.RetryOnCircuitOpen = true;
        return this;
    }

    /// <summary>
    /// Registers an asynchronous callback invoked before waiting for each retry attempt.
    /// </summary>
    /// <param name="onRetry">The callback receiving retry attempt metadata.</param>
    /// <returns>The builder instance for chaining.</returns>
    public RetryPolicyBuilder OnRetry(Func<RetryAttemptContext, ValueTask> onRetry) {
        Preca.ThrowIfNull(onRetry);
        this._options.OnRetry = onRetry;
        return this;
    }

    /// <summary>
    /// Builds an immutable, thread-safe <see cref="IRetryStrategy"/> instance.
    /// </summary>
    /// <returns>The configured <see cref="IRetryStrategy"/>.</returns>
    public IRetryStrategy Build() {
        RetryOptions snapshot = this._options.DeepClone();

        if(this._predicates.Count > 0) {
            Func<Exception, bool>[] predicates = [.. this._predicates];
            snapshot.ShouldRetry = ex => {
                for(int i = 0; i < predicates.Length; i++) {
                    if(predicates[i](ex)) {
                        return true;
                    }
                }

                return false;
            };
        }

        snapshot.Validate();
        return new RetryStrategy(snapshot);
    }

    /// <summary>
    /// Builds the configured policy and immediately executes <paramref name="operation"/> under retry protection.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>The successful result or the final result when result-based retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        return this.Build().ExecuteAsync(key, operation, cancellationToken);
    }

    /// <summary>
    /// Builds the configured policy and immediately executes <paramref name="operation"/> under retry protection.
    /// </summary>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>A task that completes when the operation succeeds or retry execution ends.</returns>
    public ValueTask ExecuteAsync(
        string key,
        Func<CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        return this.Build().ExecuteAsync(key, operation, cancellationToken);
    }

    /// <summary>
    /// Builds and executes a policy that retries transient exceptions and selected results.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="shouldRetryResult">A predicate identifying transient results.</param>
    /// <param name="cancellationToken">The caller cancellation token.</param>
    /// <returns>The successful result or the final result when retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    public ValueTask<TResult> ExecuteAsync<TResult>(
        string key,
        Func<CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default) {
        return this.Build().ExecuteAsync(key, operation, shouldRetryResult, cancellationToken);
    }

    /// <summary>
    /// Builds the configured policy and immediately executes stateful <paramref name="operation"/> under retry protection.
    /// </summary>
    /// <typeparam name="TState">The state type supplied to the operation.</typeparam>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state supplied to the operation.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>The successful result or the final result when result-based retries are exhausted.</returns>
    [OverloadResolutionPriority(1)]
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        CancellationToken cancellationToken = default) {
        return this.Build().ExecuteAsync(key, state, operation, cancellationToken);
    }

    /// <summary>
    /// Builds the configured policy and immediately executes stateful <paramref name="operation"/>, retrying on transient exceptions or when <paramref name="shouldRetryResult"/> returns <see langword="true"/>.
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
    public ValueTask<TResult> ExecuteAsync<TState, TResult>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<TResult>> operation,
        Func<TResult, bool> shouldRetryResult,
        CancellationToken cancellationToken = default) {
        return this.Build().ExecuteAsync(key, state, operation, shouldRetryResult, cancellationToken);
    }

    /// <summary>
    /// Builds the configured policy and immediately executes stateful <paramref name="operation"/> under retry protection.
    /// </summary>
    /// <typeparam name="TState">The state type supplied to the operation.</typeparam>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="state">The state supplied to the operation.</param>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="cancellationToken">The caller cancellation token; caller cancellation is not retried.</param>
    /// <returns>A task that completes when the operation succeeds or retry execution ends.</returns>
    public ValueTask ExecuteAsync<TState>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask> operation,
        CancellationToken cancellationToken = default) {
        return this.Build().ExecuteAsync(key, state, operation, cancellationToken);
    }
}