using Wiaoj.Preconditions;

namespace Wiaoj.Resilience;

/// <summary>
/// A claimed circuit probe whose owner token is kept so an abandoned attempt can return it.
/// </summary>
/// <remarks>
/// The release compares the exact owner token: a late release cannot free a replacement probe in
/// the same slot. It is safe to call when no probe was reserved.
/// </remarks>
public readonly struct CircuitProbeLease {
    private readonly CircuitProbeAdmission _admission;
    private readonly string _key;

    internal CircuitProbeLease(CircuitProbeAdmission admission, string key) {
        this._admission = admission;
        this._key = key;
    }

    /// <summary>Gets the admission decision that claimed this probe.</summary>
    public CircuitExecutionDecision Decision => this._admission.Decision;

    /// <summary>
    /// Gets whether this lease actually holds a probe reservation.
    /// </summary>
    /// <remarks>
    /// Breakers that do not participate in revertible admission (for example a custom
    /// <see cref="ICircuitBreaker"/> or <see cref="ManuallyControlledCircuitBreaker"/>) report false;
    /// their probe, if any, is owned by the breaker and cannot be returned here.
    /// </remarks>
    public bool HasReservation => this._admission.Reservation is not null;

    /// <summary>Returns this exact unused probe. Disposing without calling this leaves it to its lease expiry.</summary>
    /// <remarks>
    /// A no-op when <see cref="HasReservation"/> is false: there is no owner token to compare and release.
    /// </remarks>
    public ValueTask ReleaseAsync() => this._key is null || !this.HasReservation
        ? ValueTask.CompletedTask
        : this._admission.ReleaseUnusedAsync(this._key);
}

/// <summary>Probe-aware circuit admission for callers that must be able to roll back an unused claim.</summary>
public static class CircuitProbeExtensions {
    /// <summary>Claims a circuit probe and keeps its owner token for an explicit release.</summary>
    /// <param name="circuitBreaker">The circuit breaker to acquire from.</param>
    /// <param name="key">The identifier key of the target.</param>
    /// <param name="cancellationToken">A token to observe for cancellation requests.</param>
    /// <returns>The decision and a lease that can return the probe if the work never uses it.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="circuitBreaker"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="key"/> is empty or whitespace.</exception>
    public static async ValueTask<CircuitProbeLease> TryAcquireProbeAsync(
        this ICircuitBreaker circuitBreaker,
        string key,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(circuitBreaker);
        Preca.ThrowIfNullOrWhiteSpace(key);
        CircuitProbeAdmission admission =
            await CircuitProbeAdmission.AcquireAsync(circuitBreaker, key, cancellationToken).ConfigureAwait(false);
        return new(admission, key);
    }
}
