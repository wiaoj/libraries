using System.Diagnostics.CodeAnalysis;
using Wiaoj.LoadBalancing.Internal;

namespace Wiaoj.LoadBalancing;

public sealed partial class EndpointPool<T> {
    internal bool RequiresActiveReadiness => _options.RequireActiveReadiness;

    internal ReadinessSession StartReadinessMonitor() {
        ThrowIfReentrant();
        using(_gate.EnterScope()) {
            if(!_options.RequireActiveReadiness)
                throw new InvalidOperationException("Active readiness must be enabled on the endpoint pool.");
            if(_readinessSession is not null)
                throw new InvalidOperationException("An active readiness monitor is already running for this pool.");
            return _readinessSession = new ReadinessSession(this);
        }
    }

    // The runner sees only the endpoint value. Identity is the issued ticket object,
    // not a caller-supplied endpoint ID or generation number.
    internal sealed class ReadinessProbeTicket(T endpoint) {
        internal T Endpoint { get; } = endpoint;
    }

    internal sealed class ReadinessSession(EndpointPool<T> owner) : IDisposable {
        private IReadOnlyList<EndpointRuntime<T>> _round = [];
        private int _nextIndex;
        private ActiveProbe? _active;

        private readonly record struct ActiveProbe(
            ReadinessProbeTicket Ticket, EndpointRuntime<T> Entry, long Generation);

        internal TimeProvider Clock => owner._options.TimeProvider;

        internal void BeginRound() {
            using(owner._gate.EnterScope()) {
                ThrowUnlessIdleOwner();
                _round = owner._entries;
                _nextIndex = 0;
            }
        }

        internal bool TryBeginProbe([NotNullWhen(true)] out ReadinessProbeTicket? ticket) {
            using(owner._gate.EnterScope()) {
                ThrowUnlessIdleOwner();
                ticket = null;
                // Finish the finite round captured at BeginRound. Publication can remove or replace
                // an entry, but must not skip unchanged siblings or chase new entries indefinitely.
                while(_nextIndex < _round.Count) {
                    EndpointRuntime<T> scheduled = _round[_nextIndex++];
                    if(!TryGetCurrent(scheduled, out var entry) ||
                        entry.Accounting.Signals is not { } signals ||
                        !signals.TryReadProbeGeneration(out long generation))
                        continue;

                    ticket = new ReadinessProbeTicket(entry.Endpoint);
                    _active = new ActiveProbe(ticket, entry, generation);
                    return true;
                }
                return false;
            }
        }

        internal bool CompleteProbe(ReadinessProbeTicket ticket, bool ready) {
            EndpointTransition transition = EndpointTransition.None;
            bool startedWarmup = false;
            bool accepted;
            using(owner._gate.EnterScope()) {
                if(!ReferenceEquals(owner._readinessSession, this) ||
                    _active is not { } active || !ReferenceEquals(active.Ticket, ticket))
                    return false;

                _active = null;
                accepted = TryGetCurrent(active.Entry, out var entry) &&
                    entry.Accounting.Signals?.TryRecordReadiness(active.Generation, ready, out transition, out startedWarmup) is true;
            }
            LoadBalancingInstrumentation.EndpointChanged(owner._logger, transition);
            if(startedWarmup)
                LoadBalancingInstrumentation.EndpointChanged(owner._logger, EndpointTransition.WarmupStarted);
            return accepted;
        }

        // Same ID and endpoint value retain accounting. A truly replaced or removed-and-readded
        // registration gets new accounting; administrative changes also fence the probe generation.
        private bool TryGetCurrent(EndpointRuntime<T> scheduled, [NotNullWhen(true)] out EndpointRuntime<T>? entry) =>
            owner._entriesById.TryGetValue(scheduled.Id, out entry) &&
            ReferenceEquals(scheduled.Accounting, entry.Accounting) &&
            entry.IsEnabled && !entry.Accounting.IsDraining;

        public void Dispose() {
            using(owner._gate.EnterScope()) {
                if(!ReferenceEquals(owner._readinessSession, this))
                    return;

                _active = null;
                _round = [];
                foreach(EndpointRuntime<T> entry in owner._entries)
                    entry.Accounting.Signals?.ResetReadiness();
                owner._readinessSession = null;
            }
        }

        private void ThrowUnlessIdleOwner() {
            ObjectDisposedException.ThrowIf(!ReferenceEquals(owner._readinessSession, this), this);

            if(_active is not null)
                throw new InvalidOperationException("Finish the active readiness probe before starting another.");
        }
    }
}
