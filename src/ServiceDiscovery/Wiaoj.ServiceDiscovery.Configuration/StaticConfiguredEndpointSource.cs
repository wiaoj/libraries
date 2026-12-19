using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Wiaoj.ServiceDiscovery.Configuration;

internal sealed class StaticConfiguredEndpointSource(ImmutableArray<ServiceEndpoint> endpoints, TimeProvider clock)
        : IServiceEndpointSource {
    private const string Revision = "configured";
    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Renewal = TimeSpan.FromSeconds(15);

    public async IAsyncEnumerable<EndpointSnapshot> WatchAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default) {
        while(true) {
            cancellationToken.ThrowIfCancellationRequested();

            DateTimeOffset observedAt = clock.GetUtcNow();
            yield return EndpointSnapshot.Complete(Revision, observedAt, observedAt + Lease, endpoints);

            await Task.Delay(Renewal, clock, cancellationToken).ConfigureAwait(false);
        }
    }
}
