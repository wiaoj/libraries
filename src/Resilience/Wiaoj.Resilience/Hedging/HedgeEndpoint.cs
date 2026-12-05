namespace Wiaoj.Resilience;

/// <summary>A caller-selected endpoint and its one physical, independently owned attempt.</summary>
/// <typeparam name="TResult">The materialized result returned by the attempt.</typeparam>
public sealed class HedgeEndpoint<TResult> {
    /// <summary>Creates a named endpoint. The caller must make the key identify the actual destination.</summary>
    /// <param name="endpointKey">A stable, application-owned endpoint key.</param>
    /// <param name="attempt">One physical attempt, without automatic retries; it owns its resources until work ends.</param>
    public HedgeEndpoint(string endpointKey, Func<CancellationToken, ValueTask<TResult>> attempt) {
        Preca.ThrowIfNullOrWhiteSpace(endpointKey);
        Preca.ThrowIfNull(attempt);
        this.EndpointKey = endpointKey;
        this.Attempt = attempt;
    }

    /// <summary>Gets the endpoint key, compared using ordinal equality.</summary>
    public string EndpointKey { get; }

    internal Func<CancellationToken, ValueTask<TResult>> Attempt { get; }
}
