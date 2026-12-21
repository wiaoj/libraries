namespace Wiaoj.LoadBalancing.Http;

public sealed class LoadBalancedHttpOptions {
    internal static LoadBalancedHttpOptions Default { get; } = new();

    /// <summary>Optionally derives policy context from the outgoing request before selecting a backend.</summary>
    public Func<HttpRequestMessage, LoadBalancingContext>? ContextFactory { get; init; }

    /// <summary>Hold the lease until the response body is consumed or terminally disposed.</summary>
    /// <remarks>
    /// By default the lease is released when response headers arrive. A failed or canceled read
    /// does not release the lease by itself; resume a usable stream or dispose the response.
    /// Disposal does not wait for a pending stream factory. The adapter closes a late stream and
    /// releases the lease after in-progress body operations settle. Custom factories must honor
    /// cancellation and eventually settle so deferred cleanup can finish.
    /// This option is supported by the synchronous-selector path only. The executor-admission
    /// path releases its lease when the operation returns.
    /// </remarks>
    public bool HoldLeaseThroughResponseBody { get; init; }

    /// <summary>
    /// The total executor deadline for admission and work. It is independent of
    /// <see cref="HttpClient.Timeout"/>; set the client timeout to infinite or larger than this
    /// value when the executor path owns the deadline. Defaults to 100 seconds.
    /// </summary>
    public TimeSpan ExecutionTimeout {
        get;
        init {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.FromMilliseconds(1));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value,
                TimeSpan.FromMilliseconds(uint.MaxValue - 1));
            field = value;
        }
    } = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Optional replay-safe retry policy for the executor-admission path. Null keeps one attempt.
    /// </summary>
    /// <remarks>
    /// The HTTP handler marks only GET, HEAD and OPTIONS results as replay-safe. Any other method
    /// is reported as not replayable, so a policy cannot retry a write whose outcome is unknown.
    /// </remarks>
    public LoadBalancingRetryPolicy<HttpResponseMessage>? RetryPolicy { get; init; }
}
