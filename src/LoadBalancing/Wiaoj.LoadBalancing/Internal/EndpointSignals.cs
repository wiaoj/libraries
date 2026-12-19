namespace Wiaoj.LoadBalancing.Internal;

internal sealed class EndpointSignals(EndpointPoolOptions options, bool isEnabled) {
    private readonly Lock _gate = new();
    private long _generation;
    private int _failures;
    private long _lastFailureAt;
    private bool _cooling;
    private long _cooledAt;
    private double _latestTicks;
    private double _peakTicks;
    private long _sampleAt;
    private bool _hasSample;
    private long _readinessGeneration;
    private long _readinessRevision;
    private bool _ready;
    private bool _administrativelyEligible = isEnabled;
    private long _warmupPhase;
    private long? _warmupStartedAt = isEnabled && !options.RequireActiveReadiness && options.SlowStart is not null
        ? options.TimeProvider.GetTimestamp() : null;

    public bool TracksObservations => options.PassiveHealth is not null || options.TrackLatency;

    public bool SetAdministrativeEligibility(bool eligible) {
        if(options.SlowStart is null)
            return false;
        using(_gate.EnterScope()) {
            if(_administrativelyEligible == eligible)
                return false;
            _administrativelyEligible = eligible;
            SetWarmupPhase(eligible && !_cooling && (!options.RequireActiveReadiness || _ready)
                ? options.TimeProvider.GetTimestamp() : null);
            return _warmupStartedAt is not null;
        }
    }

    public double GetSlowStartFraction(long now, out long phase) {
        using(_gate.EnterScope()) {
            phase = _warmupPhase;
            if(options.SlowStart is not { } slowStart)
                return 1;
            if(_warmupStartedAt is not long start)
                return slowStart.InitialWeight.Value;

            double progress = Math.Clamp(options.TimeProvider.GetElapsedTime(start, now).Ticks /
                (double)slowStart.Duration.Ticks, 0, 1);
            return slowStart.InitialWeight.Value + (1 - slowStart.InitialWeight.Value) * progress;
        }
    }

    private void SetWarmupPhase(long? startedAt) {
        _warmupStartedAt = startedAt;
        _warmupPhase++;
    }

    public EndpointSignalExclusion GetExclusion(int inFlight) {
        using(_gate.EnterScope())
            return GetExclusionLocked(inFlight);
    }

    public EndpointSignalExclusion BeginObservation(int inFlight, out EndpointObservationToken observation, out long readinessRevision) {
        using(_gate.EnterScope()) {
            EndpointSignalExclusion exclusion = GetExclusionLocked(inFlight);
            observation = exclusion == EndpointSignalExclusion.None
                ? new(_generation, options.TrackLatency ? options.TimeProvider.GetTimestamp() : 0) : default;
            readinessRevision = _readinessRevision;
            return exclusion;
        }
    }

    public bool IsPendingAdmissionCurrent(EndpointObservationToken observation, long readinessRevision, int inFlight) {
        using(_gate.EnterScope())
            return inFlight > 0 && observation.Generation == _generation && readinessRevision == _readinessRevision &&
                GetExclusionLocked(inFlight - 1) == EndpointSignalExclusion.None;
    }

    public void ResetReadiness() {
        if(!options.RequireActiveReadiness)
            return;
        using(_gate.EnterScope())
            ResetReadinessLocked();
    }

    public bool TryReadProbeGeneration(out long generation) {
        using(_gate.EnterScope()) {
            generation = _readinessGeneration;
            return CooldownElapsedLocked();
        }
    }

    public bool TryRecordReadiness(long generation, bool ready, out EndpointTransition transition, out bool startedWarmup) {
        transition = EndpointTransition.None;
        startedWarmup = false;
        using(_gate.EnterScope()) {
            if(generation != _readinessGeneration)
                return false;

            if(_ready != ready) {
                _readinessRevision++;
                transition = ready ? EndpointTransition.ReadinessEstablished : EndpointTransition.LostReadiness;
                if(options.SlowStart is not null) {
                    SetWarmupPhase(ready && !_cooling && _administrativelyEligible
                    ? options.TimeProvider.GetTimestamp() : null);
                    startedWarmup = _warmupStartedAt is not null;
                }
                _ready = ready;
            }
            return true;
        }
    }

    private void ResetReadinessLocked() {
        _readinessGeneration++;
        _readinessRevision++;
        _ready = false;
        if(options.SlowStart is not null)
            SetWarmupPhase(null);
    }

    private EndpointSignalExclusion GetExclusionLocked(int inFlight) {
        if(_cooling && (inFlight != 0 || !CooldownElapsedLocked()))
            return EndpointSignalExclusion.Cooling;
        if(options.RequireActiveReadiness && !_ready)
            return EndpointSignalExclusion.Unready;
        return EndpointSignalExclusion.None;
    }

    private bool CooldownElapsedLocked() =>
        !_cooling || (options.PassiveHealth is { } health &&
            options.TimeProvider.GetElapsedTime(_cooledAt) >= health.Cooldown);

    public bool Record(EndpointObservationToken token, EndpointObservation outcome,
        out EndpointTransition transition, out bool startedWarmup) {
        transition = EndpointTransition.None;
        startedWarmup = false;
        using(_gate.EnterScope()) {
            if(token.Generation != _generation)
                return false;

            long now = options.TimeProvider.GetTimestamp();
            if(outcome == EndpointObservation.Responded) {
                if(_cooling) {
                    transition = EndpointTransition.Recovered;
                    if(options.SlowStart is not null && _administrativelyEligible && (!options.RequireActiveReadiness || _ready)) {
                        SetWarmupPhase(now);
                        startedWarmup = true;
                    }
                }

                _failures = 0;
                _cooling = false;
                if(options.TrackLatency) {
                    double elapsed = Math.Max(1, options.TimeProvider.GetElapsedTime(token.StartedAt, now).Ticks);
                    _peakTicks = _hasSample ? Math.Max(elapsed, Estimate(now)) : elapsed;
                    _latestTicks = elapsed;
                    _sampleAt = now;
                    _hasSample = true;
                }
            } else if(options.PassiveHealth is { } health) {
                if(_failures != 0 && options.TimeProvider.GetElapsedTime(_lastFailureAt, now) >= health.FailureWindow)
                    _failures = 0;

                _lastFailureAt = now;
                if(_cooling || ++_failures >= health.FailureThreshold) {
                    if(!_cooling)
                        transition = EndpointTransition.CooldownEntered;
                    _generation++;
                    _failures = 0;
                    _cooling = true;
                    _cooledAt = now;
                    if(options.RequireActiveReadiness)
                        ResetReadinessLocked();
                    else if(options.SlowStart is not null)
                        SetWarmupPhase(null);
                }
            }

            return true;
        }
    }

    public bool TryGetLatency(out TimeSpan latency) {
        using(_gate.EnterScope()) {
            if(!_hasSample) {
                latency = default;
                return false;
            }

            latency = TimeSpan.FromTicks((long)Math.Min(Estimate(options.TimeProvider.GetTimestamp()), long.MaxValue / 2));
            return true;
        }
    }

    private double Estimate(long now) {
        double elapsed = Math.Max(0, options.TimeProvider.GetElapsedTime(_sampleAt, now).Ticks);
        return _latestTicks + (_peakTicks - _latestTicks) * Math.Pow(0.5, elapsed / options.LatencyHalfLife.Ticks);
    }
}

internal enum EndpointSignalExclusion { None, Cooling, Unready }
