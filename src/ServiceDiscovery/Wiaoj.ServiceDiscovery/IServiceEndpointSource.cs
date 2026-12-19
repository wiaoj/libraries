namespace Wiaoj.ServiceDiscovery;

/// <summary>Observes the complete membership of one configured logical service.</summary>
public interface IServiceEndpointSource {
    /// <summary>
    /// Every observation replaces the preceding one, including an empty membership or a withdrawal.
    /// Revisions are opaque to callers, and are not comparable between subscriptions.
    /// Consumers must stop using an observation when its validity expires even if the stream stalls.
    /// Disposing or cancelling enumeration must release the subscription and pending I/O.
    /// </summary>
    IAsyncEnumerable<EndpointSnapshot> WatchAsync(CancellationToken cancellationToken = default);
}
