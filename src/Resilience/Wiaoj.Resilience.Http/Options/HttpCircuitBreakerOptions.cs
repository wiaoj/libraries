namespace Wiaoj.Resilience.Http;

/// <summary>
/// Configuration options for HTTP circuit breaker behavior inside an <see cref="HttpClient"/> resilience pipeline.
/// </summary>
public sealed class HttpCircuitBreakerOptions {
    /// <summary>The default timeout applied to circuit breaker state bookkeeping calls (5 seconds).</summary>
    public static readonly TimeSpan DefaultBookkeepingTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets a predicate determining whether an HTTP response is treated as a failure by the circuit breaker.
    /// Defaults to <see cref="HttpRetryOptions.IsDefaultTransientResponse"/>.
    /// </summary>
    public Func<HttpResponseMessage, bool> IsFailureResponse { get; set; } = HttpRetryOptions.IsDefaultTransientResponse;

    /// <summary>
    /// Gets or sets the timeout applied to circuit breaker <c>OnSuccessAsync</c> and <c>OnFailureAsync</c>
    /// bookkeeping calls so they are decoupled from the caller's request cancellation token.
    /// Set to <see cref="Timeout.InfiniteTimeSpan"/> to disable the bookkeeping timeout.
    /// Default is 5 seconds.
    /// </summary>
    public TimeSpan BookkeepingTimeout { get; set; } = DefaultBookkeepingTimeout;

    /// <summary>
    /// Validates the configuration values.
    /// </summary>
    public void Validate() {
        Preca.ThrowIfNull(this.IsFailureResponse);

        if(this.BookkeepingTimeout != Timeout.InfiniteTimeSpan && this.BookkeepingTimeout <= TimeSpan.Zero) {
            throw new ArgumentOutOfRangeException(
                nameof(this.BookkeepingTimeout),
                "Bookkeeping timeout must be greater than TimeSpan.Zero or equal to Timeout.InfiniteTimeSpan.");
        }
    }
}