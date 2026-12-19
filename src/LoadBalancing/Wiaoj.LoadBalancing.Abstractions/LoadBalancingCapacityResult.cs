using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;

namespace Wiaoj.LoadBalancing;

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
