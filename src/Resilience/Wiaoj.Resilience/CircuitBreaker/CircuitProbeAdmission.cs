using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience;

// Public ICircuitBreaker implementations remain source-compatible. Built-in tiers
// and composition can additionally transfer rollback ownership across layers.
internal interface IRevertibleCircuitAdmission {
    ValueTask<CircuitProbeAdmission> AcquireForCompositionAsync(string key, CancellationToken cancellationToken);
}

internal readonly record struct CircuitProbeAdmission(
    CircuitExecutionDecision Decision, IProbeReservation? Reservation, ILogger? ReleaseLogger = null) {
    public ValueTask ReleaseUnusedAsync(string key) => this.Reservation is { } reservation
        ? CircuitProbeReservations.ReleaseAsync(reservation, this.ReleaseLogger ?? NullLogger.Instance, key)
        : ValueTask.CompletedTask;

    public static async ValueTask<CircuitProbeAdmission> AcquireAsync(ICircuitBreaker breaker, string key,
        CancellationToken cancellationToken) {
        if(breaker is IRevertibleCircuitAdmission revertible) {
            return await revertible.AcquireForCompositionAsync(key, cancellationToken).ConfigureAwait(false);
        }

        return new(await breaker.TryAcquireAsync(key, cancellationToken).ConfigureAwait(false), Reservation: null);
    }
}

internal interface IProbeReservation {
    ValueTask ReleaseAsync();
}

internal sealed class ProbeReservationGroup(List<IProbeReservation> reservations, ILogger logger, string key) : IProbeReservation {
    public async ValueTask ReleaseAsync() {
        for(int i = reservations.Count - 1; i >= 0; i--) {
            await CircuitProbeReservations.ReleaseAsync(reservations[i], logger, key).ConfigureAwait(false);
        }
    }
}

internal static partial class CircuitProbeReservations {
    public static async ValueTask<IProbeReservation?> TryReserveAsync(IDistributedCounterFactory factory,
        string probeKey, int capacity, CounterExpiry expiry, ILogger logger, CancellationToken cancellationToken) {
        CounterValue token = NewToken();
        for(int i = 0; i < capacity; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            IDistributedCounter slot = GetSlot(factory, probeKey, i);
            try {
                if(await slot.TryCompareExchangeAsync(CounterValue.Zero, token, expiry, cancellationToken).ConfigureAwait(false)) {
                    return new CounterProbeReservation(slot, token, expiry);
                }
            } catch {
                // A distributed write may have succeeded even if its response was lost.
                await ReleaseAsync(new CounterProbeReservation(slot, token, expiry), logger, probeKey).ConfigureAwait(false);
                throw;
            }
        }

        return null;
    }

    // Capture existing owners before recording a real new trip. The keys are stable across
    // trips, so the distributed counter factory doesn't retain a wrapper for every generation.
    // The later revoke can only affect exactly the tokens captured here.
    public static async ValueTask<ProbeReservationGroup?> CaptureForTripAsync(IDistributedCounterFactory factory,
        string probeKey, int capacity, CounterExpiry expiry, ILogger logger, CancellationToken cancellationToken) {
        List<IProbeReservation>? occupied = null;
        try {
            for(int i = 0; i < capacity; i++) {
                IDistributedCounter slot = GetSlot(factory, probeKey, i);
                CounterValue owner = await slot.GetValueAsync(cancellationToken).ConfigureAwait(false);
                if(owner != CounterValue.Zero) {
                    (occupied ??= []).Add(new CounterProbeReservation(slot, owner, expiry));
                }
            }
        } catch(Exception error) when(!cancellationToken.IsCancellationRequested) {
            // Failure to inspect old probes must not prevent an actual trip. Unknown leases expire.
            LogProbeReleaseFailed(logger, probeKey, error);
        }

        return occupied is null ? null : new ProbeReservationGroup(occupied, logger, probeKey);
    }

    private static IDistributedCounter GetSlot(IDistributedCounterFactory factory, string probeKey, int index) =>
        factory.Create<CircuitBreakerTag, string>(FormattableString.Invariant($"{probeKey}:lease:v2:{index}"));

    public static async ValueTask ReleaseAsync(IProbeReservation reservation, ILogger logger, string key) {
        try {
            await reservation.ReleaseAsync().ConfigureAwait(false);
        } catch(Exception error) {
            // Preserve the original decision or exception. A failed release is still bounded by the lease TTL.
            LogProbeReleaseFailed(logger, key, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unable to release an unused circuit probe for {Key}; its lease will expire.")]
    private static partial void LogProbeReleaseFailed(ILogger logger, string key, Exception error);

    private static CounterValue NewToken() {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        long token;
        do {
            RandomNumberGenerator.Fill(bytes);
            token = BitConverter.ToInt64(bytes) & long.MaxValue;
        } while(token == 0);

        return new(token);
    }

    private sealed class CounterProbeReservation(IDistributedCounter counter, CounterValue token, CounterExpiry expiry) : IProbeReservation {
        public async ValueTask ReleaseAsync() {
            // A late rollback cannot free a replacement, including one in the same slot.
            await counter.TryCompareExchangeAsync(token, CounterValue.Zero, expiry, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
