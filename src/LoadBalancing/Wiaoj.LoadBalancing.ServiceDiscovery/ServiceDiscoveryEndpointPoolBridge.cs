using Wiaoj.Preconditions;
using Wiaoj.ServiceDiscovery;

namespace Wiaoj.LoadBalancing.ServiceDiscovery;

/// <summary>Outcome of applying one discovery observation to a pool.</summary>
public enum ServiceDiscoveryBridgeOutcome {
    /// <summary>The observation replaced the pool's membership.</summary>
    Applied,
    /// <summary>The same revision was already applied in this incarnation.</summary>
    Duplicate,
    /// <summary>The delivery belongs to a replaced source incarnation.</summary>
    StaleIncarnation,
    /// <summary>The observation is no longer fresh and was not applied.</summary>
    Expired,
    /// <summary>The source is temporarily unavailable; membership was cleared but the incarnation can recover.</summary>
    Unavailable,
    /// <summary>The source withdrew authority and the pool was cleared.</summary>
    Withdrawn
}

/// <summary>Result of one apply attempt.</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="AppliedEndpoints">Members submitted to the pool; zero unless <see cref="Outcome"/> is Applied.</param>
public readonly record struct ServiceDiscoveryBridgeResult(ServiceDiscoveryBridgeOutcome Outcome, int AppliedEndpoints) {
    /// <summary>Whether the pool was changed by this attempt.</summary>
    public bool Changed => Outcome is ServiceDiscoveryBridgeOutcome.Applied or ServiceDiscoveryBridgeOutcome.Withdrawn
        or ServiceDiscoveryBridgeOutcome.Unavailable;
}

/// <summary>Applies complete discovery observations to one existing load-balancing pool.</summary>
/// <remarks>
/// The bridge is transport-neutral. It does not own authentication, source parsing, retries or the
/// pool's selection policy. It only decides whether an observation may replace membership.
/// </remarks>
public sealed class ServiceDiscoveryEndpointPoolBridge<TEndpoint> {
    private readonly IEndpointPool<TEndpoint> _pool;
    private readonly Func<ServiceEndpoint, TEndpoint> _map;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();

    private long _incarnation = long.MinValue;
    private string? _revision;
    private bool _withdrawn;

    /// <summary>Creates a bridge over one pool and an explicit endpoint mapping.</summary>
    /// <param name="pool">The pool whose membership is managed.</param>
    /// <param name="map">Maps one discovered host and port to the pool's endpoint value.</param>
    /// <param name="timeProvider">Supplies the current time for freshness checks; the system clock when null.</param>
    public ServiceDiscoveryEndpointPoolBridge(IEndpointPool<TEndpoint> pool, Func<ServiceEndpoint, TEndpoint> map,
        TimeProvider? timeProvider = null) {
        Preca.ThrowIfNull(pool);
        Preca.ThrowIfNull(map);

        this._pool = pool;
        this._map = map;
        this._timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Applies one observation from the given source incarnation.
    /// </summary>
    /// <param name="incarnation">
    /// Increases for every new subscription. Deliveries from an older value are rejected; a newer
    /// value resets revision tracking because revisions are not comparable across subscriptions.
    /// </param>
    /// <param name="snapshot">The complete or withdrawn observation.</param>
    /// <param name="cancellationToken">Cancels before the pool is updated.</param>
    /// <returns>What happened to the pool.</returns>
    public ServiceDiscoveryBridgeResult Apply(long incarnation, EndpointSnapshot snapshot,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        lock(this._gate) {
            return this.ApplyCore(incarnation, snapshot, cancellationToken);
        }
    }

    private ServiceDiscoveryBridgeResult ApplyCore(long incarnation, EndpointSnapshot snapshot,
        CancellationToken cancellationToken) {
        if(incarnation < this._incarnation)
            return new(ServiceDiscoveryBridgeOutcome.StaleIncarnation, 0);
        if(incarnation > this._incarnation) {
            this._incarnation = incarnation;
            this._revision = null;
            this._withdrawn = false;
        }

        if(this._withdrawn)
            return new(ServiceDiscoveryBridgeOutcome.Withdrawn, 0);

        if(snapshot.IsWithdrawn) {
            if(this._withdrawn)
                return new(ServiceDiscoveryBridgeOutcome.Withdrawn, 0);

            this._pool.UpdateEndpoints([]);
            this._withdrawn = true;
            this._revision = null;
            return new(ServiceDiscoveryBridgeOutcome.Withdrawn, 0);
        }

        if(!snapshot.IsFreshAt(this._timeProvider.GetUtcNow()))
            return new(ServiceDiscoveryBridgeOutcome.Expired, 0);
        if(string.Equals(snapshot.Revision, this._revision, StringComparison.Ordinal))
            return new(ServiceDiscoveryBridgeOutcome.Duplicate, 0);

        EndpointDefinition<TEndpoint>[] definitions = snapshot.Endpoints
            .Select(endpoint => new EndpointDefinition<TEndpoint>(
                EndpointId.From($"{endpoint.Host}:{endpoint.Port}"), this._map(endpoint)))
            .ToArray();

        cancellationToken.ThrowIfCancellationRequested();
        this._pool.UpdateEndpoints(definitions);
        this._revision = snapshot.Revision;
        this._withdrawn = false;
        return new(ServiceDiscoveryBridgeOutcome.Applied, definitions.Length);
    }

    /// <summary>
    /// Records a temporary source loss: membership is cleared, but the same incarnation may recover
    /// with a later complete observation. An authoritative withdrawal is stronger and is not downgraded.
    /// </summary>
    /// <param name="incarnation">The source incarnation that became unavailable.</param>
    /// <param name="cancellationToken">Cancels before the pool is updated.</param>
    /// <returns>What happened to the pool.</returns>
    public ServiceDiscoveryBridgeResult MarkUnavailable(long incarnation, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        lock(this._gate) {
            return this.MarkUnavailableCore(incarnation);
        }
    }

    private ServiceDiscoveryBridgeResult MarkUnavailableCore(long incarnation) {
        if(incarnation < this._incarnation)
            return new(ServiceDiscoveryBridgeOutcome.StaleIncarnation, 0);
        if(incarnation > this._incarnation) {
            this._incarnation = incarnation;
            this._revision = null;
            this._withdrawn = false;
        }
        if(this._withdrawn)
            return new(ServiceDiscoveryBridgeOutcome.Withdrawn, 0);

        this._pool.UpdateEndpoints([]);
        this._revision = null;
        return new(ServiceDiscoveryBridgeOutcome.Unavailable, 0);
    }

    /// <summary>Applies every observation from one subscription until it ends or is cancelled.</summary>
    /// <param name="source">The discovery source.</param>
    /// <param name="incarnation">
    /// The incarnation that fences this subscription. Use a new value for every reconnect; a late delivery
    /// from the previous subscription is then rejected.
    /// </param>
    /// <param name="cancellationToken">Stops enumeration and application.</param>
    /// <returns>The number of observations that changed the pool.</returns>
    public async ValueTask<int> RunAsync(IServiceEndpointSource source, long incarnation,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(source);

        int changes = 0;
        await foreach(EndpointSnapshot snapshot in source.WatchAsync(cancellationToken).ConfigureAwait(false)) {
            if(this.Apply(incarnation, snapshot, cancellationToken).Changed)
                changes++;
        }

        return changes;
    }
}
