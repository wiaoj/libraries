using Wiaoj.Preconditions;

namespace Wiaoj.ServiceDiscovery;

/// <summary>Retains the fresh, complete membership of one logical service.</summary>
/// <remarks>Use the same clock as the source. One observation loop per service is sufficient.</remarks>
public sealed class ServiceMembershipView {
    private readonly TimeProvider _clock;
    private readonly Lock _gate = new();
    private Subscription? _current;

    /// <summary>Creates an initially unknown membership view.</summary>
    public ServiceMembershipView(TimeProvider? clock = null) => _clock = clock ?? TimeProvider.System;

    /// <summary>Observes membership until the stream ends or the caller cancels.</summary>
    /// <remarks>
    /// A new invocation detaches the previous invocation's membership immediately. It does not
    /// cancel the previous source; the previous caller still owns that invocation's cancellation.
    /// Completion, cancellation and failure of the current stream discard its retained membership.
    /// </remarks>
    public async Task ObserveAsync(IServiceEndpointSource source, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        Subscription mine = new(cancellationToken);
        lock(_gate) {
            _current = mine;
        }

        IAsyncEnumerator<EndpointSnapshot>? snapshots = null;
        try {
            snapshots = source.WatchAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            while(await snapshots.MoveNextAsync().ConfigureAwait(false)) {
                cancellationToken.ThrowIfCancellationRequested();
                EndpointSnapshot observation = snapshots.Current;
                lock(_gate) {
                    if(!ReferenceEquals(_current, mine))
                        continue;

                    mine.Observation = null;
                    long received = _clock.GetTimestamp();
                    DateTimeOffset now = _clock.GetUtcNow();
                    if(observation.IsFreshAt(now)) {
                        mine.Received = received;
                        mine.Remaining = observation.ValidUntil - now;
                        mine.Observation = observation;
                    }
                }
            }
        }
        finally {
            lock(_gate) {
                if(ReferenceEquals(_current, mine))
                    _current = null;
            }

            if(snapshots is not null)
                await snapshots.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Returns fresh membership (possibly empty), or null when membership is unknown.</summary>
    public EndpointSnapshot? Read() {
        lock(_gate) {
            Subscription? slot = _current;
            if(slot is not { Observation: { } observation } || slot.CancellationToken.IsCancellationRequested)
                return null;

            // Permanently drop this delivery if either limit is exceeded. A later clock
            // rollback must not make it usable again, even after an observed forward jump.
            if(!observation.IsFreshAt(_clock.GetUtcNow()) ||
                    _clock.GetElapsedTime(slot.Received) >= slot.Remaining) {
                slot.Observation = null;
                return null;
            }

            return observation;
        }
    }

    private sealed class Subscription(CancellationToken cancellationToken) {
        internal CancellationToken CancellationToken { get; } = cancellationToken;
        internal EndpointSnapshot? Observation;
        internal long Received;
        internal TimeSpan Remaining;
    }
}
