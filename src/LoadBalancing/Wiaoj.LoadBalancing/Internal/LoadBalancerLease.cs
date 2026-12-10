using Microsoft.Extensions.Logging;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing.Internal;

internal sealed class LoadBalancerLease<T>(
    EndpointRuntime<T> runtime,
    TimeProvider timeProvider,
    EndpointObservationToken observation, ILogger logger) : ILoadBalancerLease<T>, IEndpointObservation {
    private readonly long _startedAt = timeProvider.GetTimestamp();
    // Only leases that can record telemetry need to serialize observation against disposal.
    private readonly Lock? _observationGate = runtime.Accounting.Signals?.TracksObservations is true ? new() : null;
    private int _released;
    private bool _observed;

    public EndpointId EndpointId => runtime.Id;
    public T Endpoint => runtime.Endpoint;
    public IEndpointState<T> State => runtime;
    internal object RegistrationIdentity => runtime.Accounting;

    public TimeSpan Complete() {
        Dispose();
        return timeProvider.GetElapsedTime(_startedAt);
    }

    public void Dispose() {
        bool released;
        if(_observationGate is { } gate) {
            using(gate.EnterScope())
                released = Release();
        } else {
            released = Release();
        }

        if(released) {
            TimeSpan? elapsed = null;
            if(LoadBalancingInstrumentation.MeasuresLeaseDuration) {
                try {
                    elapsed = timeProvider.GetElapsedTime(_startedAt);
                } catch(Exception) {
                    // A telemetry-only clock sample must not interfere with release.
                }
            }
            LoadBalancingInstrumentation.LeaseReleased(elapsed);
        }
    }

    private bool Release() {
        if(Interlocked.Exchange(ref _released, 1) != 0)
            return false;

        runtime.Accounting.Decrement();
        LoadBalancingInstrumentation.DecrementActive();
        return true;
    }

    public bool TryRecord(EndpointObservation outcome) {
        Preca.ThrowIf(outcome is not (EndpointObservation.Responded or EndpointObservation.BackendFailure),
            static () => new ArgumentOutOfRangeException(nameof(outcome)));

        if(_observationGate is not { } gate || runtime.Accounting.Signals is not { } signals)
            return false;

        EndpointTransition transition;
        bool startedWarmup;
        bool recorded;
        using(gate.EnterScope()) {
            if(Volatile.Read(ref _released) != 0 || _observed)
                return false;
            _observed = true;
            recorded = signals.Record(observation, outcome, out transition, out startedWarmup);
        }
        LoadBalancingInstrumentation.EndpointChanged(logger, transition);
        if(startedWarmup)
            LoadBalancingInstrumentation.EndpointChanged(logger, EndpointTransition.WarmupStarted);
        return recorded;
    }
}
