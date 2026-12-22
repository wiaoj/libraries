using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience.Diagnostics;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Implements an atomic percentage-based circuit breaker strategy calculating error rates over rolling time windows.
/// Uses bounded concurrent probe gating during half-open recovery.
/// </summary>
public sealed class SamplingWindowCircuitBreaker : ICircuitBreaker, IRevertibleCircuitAdmission {
    private const string StrategyName = "SamplingWindow"; 

    private readonly IDistributedCounterFactory _counterFactory;
    private readonly SamplingWindowCircuitBreakerOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SamplingWindowCircuitBreaker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="SamplingWindowCircuitBreaker"/> class.
    /// </summary>
    public SamplingWindowCircuitBreaker(
        IDistributedCounterFactory counterFactory,
        SamplingWindowCircuitBreakerOptions options)
        : this(counterFactory, options, TimeProvider.System, NullLogger<SamplingWindowCircuitBreaker>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SamplingWindowCircuitBreaker"/> class with a custom time provider.
    /// </summary>
    public SamplingWindowCircuitBreaker(
        IDistributedCounterFactory counterFactory,
        SamplingWindowCircuitBreakerOptions options,
        TimeProvider timeProvider)
        : this(counterFactory, options, timeProvider, NullLogger<SamplingWindowCircuitBreaker>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SamplingWindowCircuitBreaker"/> class with custom time provider and logger.
    /// </summary>
    public SamplingWindowCircuitBreaker(
        IDistributedCounterFactory counterFactory,
        SamplingWindowCircuitBreakerOptions options,
        TimeProvider timeProvider,
        ILogger<SamplingWindowCircuitBreaker> logger) {
        Preca.ThrowIfNull(counterFactory);
        Preca.ThrowIfNull(options);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        options.Validate();
        this._counterFactory = counterFactory;
        this._options = options;
        this._timeProvider = timeProvider;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public async ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) =>
        (await this.AcquireForCompositionAsync(key, cancellationToken).ConfigureAwait(false)).Decision;

    ValueTask<CircuitProbeAdmission> IRevertibleCircuitAdmission.AcquireForCompositionAsync(string key, CancellationToken cancellationToken) =>
        this.AcquireForCompositionAsync(key, cancellationToken);

    private async ValueTask<CircuitProbeAdmission> AcquireForCompositionAsync(string key, CancellationToken cancellationToken) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        IDistributedCounter tripped = this._counterFactory.Create<CircuitBreakerTag, string>(FormatTrippedKey(key));
        while(true) {
            CounterValue generation = await tripped.GetValueAsync(cancellationToken).ConfigureAwait(false);
            if(generation.Value <= 0) {
                CircuitExecutionDecision allowed = CircuitExecutionDecision.Allowed();
                ResilienceDiagnostics.RecordDecision(this._logger, StrategyName, key, allowed);
                return new(allowed, Reservation: null);
            }

            DateTimeOffset now = this._timeProvider.GetUtcNow();
            DateTimeOffset blockedUntil = new(generation.Value, TimeSpan.Zero);
            if(blockedUntil > now) {
                var denied = CircuitExecutionDecision.Denied(blockedUntil - now);
                ResilienceDiagnostics.RecordDecision(this._logger, StrategyName, key, denied);
                return new(denied, Reservation: null);
            }

            IProbeReservation? reservation = await CircuitProbeReservations.TryReserveAsync(this._counterFactory,
                FormatProbeKey(key), this._options.PermittedNumberOfCallsInHalfOpenState, CounterExpiry.From(this._options.BreakDuration * 2),
                this._logger, cancellationToken).ConfigureAwait(false);
            if(reservation is null) {
                var deniedProbe = CircuitExecutionDecision.Denied(TimeSpan.FromSeconds(1));
                ResilienceDiagnostics.RecordDecision(this._logger, StrategyName, key, deniedProbe);
                return new(deniedProbe, Reservation: null);
            }

            bool keep = false;
            try {
                if(await tripped.GetValueAsync(cancellationToken).ConfigureAwait(false) == generation) {
                    cancellationToken.ThrowIfCancellationRequested();
                    CircuitExecutionDecision probe = CircuitExecutionDecision.HalfOpenProbe();
                    ResilienceDiagnostics.RecordDecision(this._logger, StrategyName, key, probe);
                    keep = true;
                    return new(probe, reservation, this._logger);
                }
            } finally {
                if(!keep) {
                    await CircuitProbeReservations.ReleaseAsync(reservation, this._logger, key).ConfigureAwait(false);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <inheritdoc/>
    public async ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        string trippedKey = FormatTrippedKey(key);
        IDistributedCounter trippedCounter = this._counterFactory.Create<CircuitBreakerTag, string>(trippedKey);

        CounterValue trippedVal = await trippedCounter.GetValueAsync(cancellationToken).ConfigureAwait(false);

        if(trippedVal.Value <= 0) {
            return CircuitState.Closed;
        }

        DateTimeOffset blockedUntil = new(trippedVal.Value, TimeSpan.Zero);
        return blockedUntil > this._timeProvider.GetUtcNow()
            ? CircuitState.Open
            : CircuitState.HalfOpen;
    }

    /// <inheritdoc/>
    public async ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);

        long windowId = GetCurrentWindowId();
        string successKey = FormatSuccessKey(key, windowId);
        string trippedKey = FormatTrippedKey(key);

        IDistributedCounter successCounter = this._counterFactory.Create<CircuitBreakerTag, string>(successKey);
        IDistributedCounter trippedCounter = this._counterFactory.Create<CircuitBreakerTag, string>(trippedKey);

        CounterExpiry expiry = CounterExpiry.From(this._options.SamplingWindow * 2);
        await successCounter.IncrementAsync(1, expiry, cancellationToken).ConfigureAwait(false);

        CounterValue trippedVal = await trippedCounter.GetValueAsync(cancellationToken).ConfigureAwait(false);

        if(trippedVal.Value > 0) {
            DateTimeOffset now = this._timeProvider.GetUtcNow();
            DateTimeOffset blockedUntil = new(trippedVal.Value, TimeSpan.Zero);

            if(now >= blockedUntil) {
                await trippedCounter.ResetAsync(cancellationToken).ConfigureAwait(false);
                ResilienceDiagnostics.RecordSuccess(this._logger, StrategyName, key, wasRecovered: true);
                return;
            }
        }

        // A success from a request admitted before the trip does not recover a circuit that is still open.
        ResilienceDiagnostics.RecordSuccess(this._logger, StrategyName, key, wasRecovered: false);
    }

    /// <inheritdoc/>
    public async ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);

        string trippedKey = FormatTrippedKey(key);
        IDistributedCounter trippedCounter = this._counterFactory.Create<CircuitBreakerTag, string>(trippedKey);

        CounterValue currentTrip = await trippedCounter.GetValueAsync(cancellationToken).ConfigureAwait(false);
        if(currentTrip.Value > 0) {
            await TripAsync(key, trippedCounter, cancellationToken).ConfigureAwait(false);
            return;
        }

        long windowId = GetCurrentWindowId();
        string successKey = FormatSuccessKey(key, windowId);
        string failureKey = FormatFailureKey(key, windowId);

        IDistributedCounter successCounter = this._counterFactory.Create<CircuitBreakerTag, string>(successKey);
        IDistributedCounter failureCounter = this._counterFactory.Create<CircuitBreakerTag, string>(failureKey);

        CounterExpiry expiry = CounterExpiry.From(this._options.SamplingWindow * 2);
        CounterValue newFailureVal = await failureCounter.IncrementAsync(1, expiry, cancellationToken).ConfigureAwait(false);
        CounterValue successVal = await successCounter.GetValueAsync(cancellationToken).ConfigureAwait(false);

        long totalRequests = successVal.Value + newFailureVal.Value;
        double failureRate = totalRequests > 0 ? (double)newFailureVal.Value / totalRequests : 0.0;

        ResilienceDiagnostics.RecordFailure(this._logger, StrategyName, key, failureRate);

        if(totalRequests >= this._options.MinimumThroughput && failureRate >= this._options.FailureRateThreshold) {
            await TripAsync(key, trippedCounter, cancellationToken).ConfigureAwait(false);
            ResilienceDiagnostics.RecordTrip(this._logger, StrategyName, key, "SamplingWindowFailureRateThresholdExceeded", this._options.BreakDuration);
        }
    }

    private async ValueTask TripAsync(string key, IDistributedCounter trippedCounter, CancellationToken cancellationToken) {
        CounterExpiry tripExpiry = CounterExpiry.From(this._options.BreakDuration * 2);
        ProbeReservationGroup? oldProbes = await CircuitProbeReservations.CaptureForTripAsync(this._counterFactory,
            FormatProbeKey(key), this._options.PermittedNumberOfCallsInHalfOpenState, tripExpiry, this._logger, cancellationToken).ConfigureAwait(false);
        DateTimeOffset blockedUntil = this._timeProvider.GetUtcNow().Add(this._options.BreakDuration);
        await trippedCounter.SetAsync(blockedUntil.UtcTicks, tripExpiry, cancellationToken).ConfigureAwait(false);
        if(oldProbes is not null) {
            await oldProbes.ReleaseAsync().ConfigureAwait(false);
        }
    }

    private long GetCurrentWindowId() {
        return this._timeProvider.GetUtcNow().UtcTicks / this._options.SamplingWindow.Ticks;
    }

    private string FormatSuccessKey(string key, long windowId) {
        return $"{this._options.KeyPrefix}sw:succ:{key}:{windowId}";
    }

    private string FormatFailureKey(string key, long windowId) {
        return $"{this._options.KeyPrefix}sw:fail:{key}:{windowId}";
    }

    private string FormatTrippedKey(string key) {
        return $"{this._options.KeyPrefix}sw:open:{key}";
    }

    private string FormatProbeKey(string key) {
        return $"{this._options.KeyPrefix}sw:probe:{key}";
    }
}