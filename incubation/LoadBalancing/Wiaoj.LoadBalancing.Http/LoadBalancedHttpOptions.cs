namespace Wiaoj.LoadBalancing.Http;

public sealed class LoadBalancedHttpOptions {
    internal static LoadBalancedHttpOptions Default { get; } = new();

    /// <summary>Optionally derives policy context from the outgoing request before selecting a backend.</summary>
    public Func<HttpRequestMessage, LoadBalancingContext>? ContextFactory { get; init; }

    /// <summary>Hold the lease until the response body is consumed, disposed, or fails to read.</summary>
    /// <remarks>By default the lease is released when response headers arrive.</remarks>
    public bool HoldLeaseThroughResponseBody { get; init; }
}
