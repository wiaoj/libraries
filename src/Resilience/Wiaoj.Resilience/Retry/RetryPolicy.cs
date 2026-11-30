using Wiaoj.Primitives;

namespace Wiaoj.Resilience;

/// <summary>
/// Provides static factory and fluent entry points for creating <see cref="IRetryStrategy"/> instances without dependency injection.
/// </summary>
public static class RetryPolicy {
    /// <summary>
    /// Gets a shared default retry strategy using <see cref="RetryOptions"/> defaults
    /// (3 retries after the initial attempt, with 1-second base exponential backoff and jitter).
    /// </summary>
    public static IRetryStrategy Default { get; } = new RetryStrategy(new RetryOptions());

    /// <summary>
    /// Gets a new <see cref="RetryPolicyBuilder"/> instance for fluently configuring a custom retry strategy.
    /// </summary>
    public static RetryPolicyBuilder Builder => new();

    /// <summary>
    /// Creates an <see cref="IRetryStrategy"/> configured by the specified delegate.
    /// </summary>
    /// <param name="configure">The delegate that configures the retry options.</param>
    /// <returns>The configured retry strategy.</returns>
    public static IRetryStrategy Create(Action<RetryOptions> configure) {
        Preca.ThrowIfNull(configure);

        RetryOptions options = new();
        configure(options);
        options.Validate();

        return new RetryStrategy(options);
    }

    /// <summary>
    /// Creates an <see cref="IRetryStrategy"/> with a truly constant delay (jitter disabled) between retry attempts.
    /// </summary>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <returns>The configured retry strategy.</returns>
    public static IRetryStrategy Constant(int maxRetryAttempts, TimeSpan delay) {
        Preca.ThrowIfLessThan(maxRetryAttempts, 0);
        Preca.ThrowIfNegative(delay);

        return new RetryStrategy(new RetryOptions {
            MaxRetryAttempts = maxRetryAttempts,
            Delay = delay,
            MaxDelay = delay,
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero
        });
    }

    /// <summary>
    /// Creates an <see cref="IRetryStrategy"/> with a linearly increasing delay and default jitter between retry attempts.
    /// </summary>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <returns>The configured retry strategy.</returns>
    public static IRetryStrategy Linear(int maxRetryAttempts, TimeSpan delay) {
        TimeSpan maxDelay = delay > RetryOptions.DefaultMaxDelay ? delay : RetryOptions.DefaultMaxDelay;
        return Linear(maxRetryAttempts, delay, maxDelay);
    }

    /// <summary>
    /// Creates an <see cref="IRetryStrategy"/> with a capped linearly increasing delay and default jitter between retry attempts.
    /// </summary>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <param name="maxDelay">The upper bound on a computed retry delay.</param>
    /// <returns>The configured retry strategy.</returns>
    public static IRetryStrategy Linear(int maxRetryAttempts, TimeSpan delay, TimeSpan maxDelay) {
        Preca.ThrowIfLessThan(maxRetryAttempts, 0);
        Preca.ThrowIfNegative(delay);
        Preca.ThrowIfNegative(maxDelay);

        return new RetryStrategy(new RetryOptions {
            MaxRetryAttempts = maxRetryAttempts,
            Delay = delay,
            MaxDelay = maxDelay,
            BackoffType = RetryBackoffType.Linear
        });
    }

    /// <summary>
    /// Creates an <see cref="IRetryStrategy"/> with an exponentially increasing delay and default jitter between retry attempts.
    /// </summary>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <returns>The configured retry strategy.</returns>
    public static IRetryStrategy Exponential(int maxRetryAttempts, TimeSpan delay) {
        TimeSpan maxDelay = delay > RetryOptions.DefaultMaxDelay ? delay : RetryOptions.DefaultMaxDelay;
        return Exponential(maxRetryAttempts, delay, maxDelay);
    }

    /// <summary>
    /// Creates an <see cref="IRetryStrategy"/> with a capped exponentially increasing delay and default jitter between retry attempts.
    /// </summary>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <param name="maxDelay">The upper bound on a computed retry delay.</param>
    /// <returns>The configured retry strategy.</returns>
    public static IRetryStrategy Exponential(int maxRetryAttempts, TimeSpan delay, TimeSpan maxDelay) {
        Preca.ThrowIfLessThan(maxRetryAttempts, 0);
        Preca.ThrowIfNegative(delay);
        Preca.ThrowIfNegative(maxDelay);

        return new RetryStrategy(new RetryOptions {
            MaxRetryAttempts = maxRetryAttempts,
            Delay = delay,
            MaxDelay = maxDelay,
            BackoffType = RetryBackoffType.Exponential
        });
    }

    /// <summary>
    /// Starts building a retry policy that handles exceptions assignable to <typeparamref name="TException"/>.
    /// </summary>
    /// <typeparam name="TException">The exception type to match.</typeparam>
    /// <returns>The builder for further configuration.</returns>
    public static RetryPolicyBuilder Handle<TException>() where TException : Exception {
        return new RetryPolicyBuilder().Or<TException>();
    }

    /// <summary>
    /// Starts building a retry policy using a custom exception predicate.
    /// </summary>
    /// <param name="predicate">The predicate identifying retryable exceptions.</param>
    /// <returns>The builder for further configuration.</returns>
    public static RetryPolicyBuilder HandleWhen(Func<Exception, bool> predicate) {
        Preca.ThrowIfNull(predicate);
        return new RetryPolicyBuilder().OrWhen(predicate);
    }
}