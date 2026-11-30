using System.Diagnostics;

namespace Wiaoj.Resilience.Http;

/// <summary>
/// Describes a scheduled HTTP retry attempt triggered by a transient exception or response status code.
/// </summary>
[DebuggerDisplay("Key={Key}, Attempt={AttemptNumber}/{MaxRetryAttempts}, Delay={Delay}")]
public readonly record struct HttpRetryAttemptContext {
    /// <summary>Gets the resilience key associated with the HTTP pipeline.</summary>
    public string Key { get; }

    /// <summary>Gets the 1-based retry attempt number about to be executed.</summary>
    public int AttemptNumber { get; }

    /// <summary>Gets the configured maximum number of retry attempts.</summary>
    public int MaxRetryAttempts { get; }

    /// <summary>Gets the delay that will be awaited before executing this retry attempt.</summary>
    public TimeSpan Delay { get; }

    /// <summary>Gets the HTTP request being retried.</summary>
    public HttpRequestMessage Request { get; }

    /// <summary>Gets the HTTP response that triggered the retry, if an HTTP response was received.</summary>
    public HttpResponseMessage? Response { get; }

    /// <summary>Gets the exception that triggered the retry, if an exception was thrown.</summary>
    public Exception? Exception { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpRetryAttemptContext"/> struct.
    /// </summary>
    /// <param name="key">The resilience key.</param>
    /// <param name="attemptNumber">The 1-based retry attempt number.</param>
    /// <param name="maxRetryAttempts">The maximum configured retry attempts.</param>
    /// <param name="delay">The computed delay before the retry executes.</param>
    /// <param name="request">The HTTP request message.</param>
    /// <param name="response">The HTTP response message, if available.</param>
    /// <param name="exception">The triggering exception, if available.</param>
    public HttpRetryAttemptContext(
        string key,
        int attemptNumber,
        int maxRetryAttempts,
        TimeSpan delay,
        HttpRequestMessage request,
        HttpResponseMessage? response,
        Exception? exception) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        Preca.ThrowIfLessThan(attemptNumber, 1);
        Preca.ThrowIfLessThan(maxRetryAttempts, 1);
        Preca.ThrowIfNegative(delay);
        Preca.ThrowIfNull(request);

        this.Key = key;
        this.AttemptNumber = attemptNumber;
        this.MaxRetryAttempts = maxRetryAttempts;
        this.Delay = delay;
        this.Request = request;
        this.Response = response;
        this.Exception = exception;
    }
}