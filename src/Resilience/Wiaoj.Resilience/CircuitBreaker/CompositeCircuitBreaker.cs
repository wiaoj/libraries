using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Preconditions;
using Wiaoj.Resilience.Diagnostics;

namespace Wiaoj.Resilience;

/// <summary>
/// A composite <see cref="ICircuitBreaker"/> that evaluates multiple circuit breaker tiers in sequence.
/// If any tier is in the <see cref="CircuitState.Open"/> state, execution is denied and subsequent tiers are short-circuited.
/// </summary>
public sealed class CompositeCircuitBreaker : ICircuitBreaker, IRevertibleCircuitAdmission {
    private const string StrategyName = "CompositeCircuitBreaker";
    private readonly IReadOnlyList<ICircuitBreaker> _breakers;
    private readonly ILogger<CompositeCircuitBreaker> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeCircuitBreaker"/> class.
    /// </summary>
    /// <param name="breakers">The sequence of child circuit breakers to evaluate in order.</param>
    public CompositeCircuitBreaker(params IReadOnlyList<ICircuitBreaker> breakers)
        : this(breakers, NullLogger<CompositeCircuitBreaker>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="CompositeCircuitBreaker"/> class with diagnostic logging.
    /// </summary>
    /// <param name="breakers">The sequence of child circuit breakers to evaluate in order.</param>
    /// <param name="logger">The logger instance.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="breakers"/> or <paramref name="logger"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="breakers"/> is empty.</exception>
    public CompositeCircuitBreaker(IReadOnlyList<ICircuitBreaker> breakers, ILogger<CompositeCircuitBreaker> logger) {
        Preca.ThrowIfNull(breakers);
        Preca.ThrowIfNull(logger);

        if(breakers.Count == 0) {
            throw new ArgumentException("Composite circuit breaker requires at least one breaker tier.", nameof(breakers));
        }

        this._breakers = breakers;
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

        List<IProbeReservation>? reservations = null;
        bool isHalfOpenProbe = false;
        bool committed = false;
        try {
            for(int i = 0; i < this._breakers.Count; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                CircuitProbeAdmission admission = await CircuitProbeAdmission.AcquireAsync(this._breakers[i], key, cancellationToken)
                    .ConfigureAwait(false);
                if(admission.Reservation is { } reservation) {
                    (reservations ??= []).Add(reservation);
                }
                cancellationToken.ThrowIfCancellationRequested();

                if(!admission.Decision.IsAllowed) {
                    var denied = CircuitExecutionDecision.Denied(admission.Decision.RetryAfter ?? TimeSpan.FromSeconds(1));
                    ResilienceDiagnostics.RecordDecision(this._logger, StrategyName, key, denied);
                    return new(denied, Reservation: null);
                }

                isHalfOpenProbe |= admission.Decision.State == CircuitState.HalfOpen;
            }

            CircuitExecutionDecision allowed = isHalfOpenProbe ? CircuitExecutionDecision.HalfOpenProbe() : CircuitExecutionDecision.Allowed();
            ResilienceDiagnostics.RecordDecision(this._logger, StrategyName, key, allowed);
            CircuitProbeAdmission result = new(allowed,
                reservations is null ? null : new ProbeReservationGroup(reservations, this._logger, key), this._logger);
            committed = true;
            return result;
        } finally {
            if(!committed && reservations is not null) {
                for(int i = reservations.Count - 1; i >= 0; i--) {
                    await CircuitProbeReservations.ReleaseAsync(reservations[i], this._logger, key).ConfigureAwait(false);
                }
            }
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Reports the most restrictive state across the tiers: <see cref="CircuitState.Open"/> if any tier is open
    /// (remaining tiers are short-circuited), otherwise <see cref="CircuitState.HalfOpen"/> if any tier is recovering,
    /// otherwise <see cref="CircuitState.Closed"/>. No tier is acquired from, so no trial probe is consumed.
    /// </remarks>
    public async ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);
        cancellationToken.ThrowIfCancellationRequested();

        CircuitState aggregate = CircuitState.Closed;

        for(int i = 0; i < this._breakers.Count; i++) {
            CircuitState state = await this._breakers[i].GetStateAsync(key, cancellationToken).ConfigureAwait(false);

            if(state == CircuitState.Open) {
                return CircuitState.Open;
            }

            if(state == CircuitState.HalfOpen) {
                aggregate = CircuitState.HalfOpen;
            }
        }

        return aggregate;
    }

    /// <inheritdoc/>
    public async ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);

        for(int i = 0; i < this._breakers.Count; i++) {
            await this._breakers[i].OnSuccessAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrWhiteSpace(key);

        for(int i = 0; i < this._breakers.Count; i++) {
            await this._breakers[i].OnFailureAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }
}