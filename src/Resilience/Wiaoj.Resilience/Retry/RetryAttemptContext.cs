using System.Diagnostics;

namespace Wiaoj.Resilience;

/// <summary>
/// Describes a scheduled retry attempt after a transient failure or retryable result.
/// </summary>
[DebuggerDisplay("Key={Key}, Attempt={AttemptNumber}/{MaxRetryAttempts}, Delay={Delay}")]
public readonly record struct RetryAttemptContext {
    /// <summary>Gets the identifier key of the target operation.</summary>
    public string Key { get; }

    /// <summary>Gets the 1-based retry attempt number about to be executed.</summary>
    public int AttemptNumber { get; }

    /// <summary>Gets the configured maximum number of retry attempts.</summary>
    public int MaxRetryAttempts { get; }

    /// <summary>Gets the delay that will be awaited before executing this retry attempt.</summary>
    public TimeSpan Delay { get; }

    /// <summary>Gets the exception that triggered this retry attempt, if triggered by an exception.</summary>
    public Exception? Exception { get; }

    /// <summary>Gets the operation result that triggered this retry attempt, if triggered by a result predicate.</summary>
    public object? Result { get; }

    /// <summary>Gets a value indicating whether this retry attempt was triggered by a result predicate rather than an exception.</summary>
    public bool IsResultRetry => this.Exception is null;

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryAttemptContext"/> struct for an exception-triggered retry.
    /// </summary>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="attemptNumber">The 1-based number of the scheduled retry.</param>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <param name="exception">The failure that triggered retry, if applicable.</param>
    public RetryAttemptContext(
        string key,
        int attemptNumber,
        int maxRetryAttempts,
        TimeSpan delay,
        Exception exception)
        : this(key, attemptNumber, maxRetryAttempts, delay, result: null, exception) {
        Preca.ThrowIfNull(exception);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryAttemptContext"/> struct.
    /// </summary>
    /// <param name="key">The operation key used for diagnostics.</param>
    /// <param name="attemptNumber">The 1-based number of the scheduled retry.</param>
    /// <param name="maxRetryAttempts">The number of attempts allowed after the initial attempt.</param>
    /// <param name="delay">The configured initial delay before retrying.</param>
    /// <param name="result">The result that triggered retry, if applicable.</param>
    /// <param name="exception">The failure that triggered retry, if applicable.</param>
    public RetryAttemptContext(
        string key,
        int attemptNumber,
        int maxRetryAttempts,
        TimeSpan delay,
        object? result,
        Exception? exception) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfLessThan(attemptNumber, 1);
        Preca.ThrowIfLessThan(maxRetryAttempts, 1);
        Preca.ThrowIfNegative(delay);

        this.Key = key;
        this.AttemptNumber = attemptNumber;
        this.MaxRetryAttempts = maxRetryAttempts;
        this.Delay = delay;
        this.Result = result;
        this.Exception = exception;
    }
}