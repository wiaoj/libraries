using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience.Diagnostics;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

/// <summary>
/// Implements an atomic circuit breaker strategy that trips to <see cref="CircuitState.Open"/>
/// when consecutive transient failures reach a configured threshold.
/// </summary>
public sealed class ConsecutiveFailuresCircuitBreaker : ICircuitBreaker, IRevertibleCircuitAdmission {
    private const string StrategyName = "ConsecutiveFailures";

    private readonly IDistributedCounterFactory _counterFactory;
    private readonly CircuitBreakerOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ConsecutiveFailuresCircuitBreaker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConsecutiveFailuresCircuitBreaker"/> class.
    /// </summary>
    public ConsecutiveFailuresCircuitBreaker(
        IDistributedCounterFactory counterFactory,
        CircuitBreakerOptions options)
        : this(counterFactory, options, TimeProvider.System, NullLogger<ConsecutiveFailuresCircuitBreaker>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConsecutiveFailuresCircuitBreaker"/> class with a custom time provider.
    /// </summary>
    public ConsecutiveFailuresCircuitBreaker(
        IDistributedCounterFactory counterFactory,
        CircuitBreakerOptions options,
        TimeProvider timeProvider)
        : this(counterFactory, options, timeProvider, NullLogger<ConsecutiveFailuresCircuitBreaker>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="ConsecutiveFailuresCircuitBreaker"/> class with custom time provider and logger.
    /// </summary>
    public ConsecutiveFailuresCircuitBreaker(
        IDistributedCounterFactory counterFactory,
        CircuitBreakerOptions options,
        TimeProvider timeProvider,
        ILogger<ConsecutiveFailuresCircuitBreaker> logger) {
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
                FormatProbeKey(key), 1, CounterExpiry.From(this._options.BreakDuration * 2),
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

        string failuresKey = FormatFailuresKey(key);
        string trippedKey = FormatTrippedKey(key);

        IDistributedCounter failuresCounter = this._counterFactory.Create<CircuitBreakerTag, string>(failuresKey);
        IDistributedCounter trippedCounter = this._counterFactory.Create<CircuitBreakerTag, string>(trippedKey);

        await failuresCounter.ResetAsync(cancellationToken).ConfigureAwait(false);

        CounterValue currentTripVal = await trippedCounter.GetValueAsync(cancellationToken).ConfigureAwait(false);

        if(currentTripVal.Value > 0) {
            DateTimeOffset now = this._timeProvider.GetUtcNow();
            DateTimeOffset blockedUntil = new(currentTripVal.Value, TimeSpan.Zero);

            if(now >= blockedUntil) {
                await trippedCounter.ResetAsync(cancellationToken).ConfigureAwait(false);
                ResilienceDiagnostics.RecordSuccess(this._logger, StrategyName, key, wasRecovered: true);
                return;
            }
        }

        ResilienceDiagnostics.RecordSuccess(this._logger, StrategyName, key, wasRecovered: false);
    }

    /// <inheritdoc/>
    public async ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);

        string failuresKey = FormatFailuresKey(key);
        string trippedKey = FormatTrippedKey(key);

        IDistributedCounter failuresCounter = this._counterFactory.Create<CircuitBreakerTag, string>(failuresKey);
        IDistributedCounter trippedCounter = this._counterFactory.Create<CircuitBreakerTag, string>(trippedKey);

        CounterValue currentTripVal = await trippedCounter.GetValueAsync(cancellationToken).ConfigureAwait(false);
        if(currentTripVal.Value > 0) {
            // Still Open is not a transition; a failed HalfOpen probe is one and re-opens the circuit.
            DateTimeOffset blockedUntil = new(currentTripVal.Value, TimeSpan.Zero);
            bool wasHalfOpen = this._timeProvider.GetUtcNow() >= blockedUntil;
            await TripAsync(key, trippedCounter, cancellationToken, recordTrip: wasHalfOpen).ConfigureAwait(false);
            return;
        }

        CounterExpiry failureExpiry = CounterExpiry.From(this._options.BreakDuration * 2);
        CounterValue newFailureCount = await failuresCounter.IncrementAsync(1, failureExpiry, cancellationToken).ConfigureAwait(false);

        ResilienceDiagnostics.RecordFailure(this._logger, StrategyName, key, newFailureCount.Value);

        if(newFailureCount.Value >= this._options.FailureThreshold) {
            await TripAsync(key, trippedCounter, cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask TripAsync(string key, IDistributedCounter trippedCounter, CancellationToken cancellationToken,
        bool recordTrip = true) {
        CounterExpiry tripExpiry = CounterExpiry.From(this._options.BreakDuration * 2);
        ProbeReservationGroup? oldProbes = await CircuitProbeReservations.CaptureForTripAsync(this._counterFactory,
            FormatProbeKey(key), 1, tripExpiry, this._logger, cancellationToken).ConfigureAwait(false);
        DateTimeOffset blockedUntil = this._timeProvider.GetUtcNow().Add(this._options.BreakDuration);
        await trippedCounter.SetAsync(blockedUntil.UtcTicks, tripExpiry, cancellationToken).ConfigureAwait(false);
        if(oldProbes is not null) {
            await oldProbes.ReleaseAsync().ConfigureAwait(false);
        }

        if(recordTrip) {
            ResilienceDiagnostics.RecordTrip(this._logger, StrategyName, key, "ConsecutiveFailuresThresholdExceeded", this._options.BreakDuration);
        }
    }

    private string FormatFailuresKey(string key) {
        return $"{this._options.KeyPrefix}cf:fail:{key}";
    }

    private string FormatTrippedKey(string key) {
        return $"{this._options.KeyPrefix}cf:open:{key}";
    }

    private string FormatProbeKey(string key) {
        return $"{this._options.KeyPrefix}cf:probe:{key}";
    }
}