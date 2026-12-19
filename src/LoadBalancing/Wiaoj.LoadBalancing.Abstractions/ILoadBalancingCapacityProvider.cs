using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

/// <summary>Optional authority for reserving capacity before an operation is allowed to start.</summary>
/// <remarks>This contract does not prescribe in-process or cross-host coordination.</remarks>
public interface ILoadBalancingCapacityProvider {
    /// <summary>Returns one owned reservation or a non-grant. Cancellation propagates separately.</summary>
    /// <remarks>
    /// A provider retains responsibility for releasing any grant it never transfers, including a late
    /// reservation after cancellation or uncertain completion. A caller must not start work or assume a retry is
    /// safe after an unavailable result. A granted reservation belongs to the caller even if cancellation has
    /// arrived by the time it is observed. Reservation disposal must not wait for the completion of the
    /// admission or lease disposal that is invoking it.
    /// </remarks>
    ValueTask<LoadBalancingCapacityResult> ReserveAsync(
        LoadBalancingCapacityRequest request, CancellationToken cancellationToken = default);
}

public enum LoadBalancingCapacityStatus {
    Unavailable,
    Busy,
    Granted
}

public enum LoadBalancingCapacityBusyScope {
    Pool,
    Endpoint
}

/// <summary>A capacity decision. Only a grant carries a reservation.</summary>
public sealed class LoadBalancingCapacityResult {
    private LoadBalancingCapacityResult(LoadBalancingCapacityStatus status, IAsyncDisposable? reservation = null,
        LoadBalancingCapacityBusyScope? busyScope = null) {
        Status = status;
        Reservation = reservation;
        BusyScope = busyScope;
    }

    /// <summary>The shared pool is full; picking another endpoint cannot help.</summary>
    public static LoadBalancingCapacityResult PoolBusy { get; } =
        new(LoadBalancingCapacityStatus.Busy, busyScope: LoadBalancingCapacityBusyScope.Pool);

    /// <summary>Only the requested endpoint is full.</summary>
    public static LoadBalancingCapacityResult EndpointBusy { get; } =
        new(LoadBalancingCapacityStatus.Busy, busyScope: LoadBalancingCapacityBusyScope.Endpoint);

    public static LoadBalancingCapacityResult Unavailable { get; } = new(LoadBalancingCapacityStatus.Unavailable);

    /// <summary>Transfers ownership of the reservation to the caller.</summary>
    /// <remarks>Disposal releases reserved capacity after the operation has actually stopped, not when a waiter gives up.</remarks>
    public static LoadBalancingCapacityResult Granted(IAsyncDisposable reservation) {
        Preca.ThrowIfNull(reservation);
        return new(LoadBalancingCapacityStatus.Granted, reservation);
    }

    public LoadBalancingCapacityStatus Status { get; }
    public IAsyncDisposable? Reservation { get; }
    public LoadBalancingCapacityBusyScope? BusyScope { get; }

    public bool TryGetReservation([NotNullWhen(true)] out IAsyncDisposable? reservation) {
        reservation = Reservation;
        return reservation is not null;
    }
}
