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
    /// </remarks>
    public bool HoldLeaseThroughResponseBody { get; init; }
}
