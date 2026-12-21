using Wiaoj.Preconditions;

namespace Wiaoj.RateLimiting.Internal;

internal sealed class AtomicConcurrencyLimiter<TRequest>(
    string name, PartitionRule<TRequest, ConcurrencySettings>[] rules) : IConcurrencyLimiter<TRequest> where TRequest : notnull {
    private readonly string _root = PartitionKey.Root(name);
    private readonly ConcurrencyReservations _reservations = new(rules.Select(r => r.Settings));

    public ConcurrencyAcquisition TryAcquire(TRequest request, CancellationToken cancellationToken = default) {
        Preca.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // No user code runs under the gate. The permit retains this snapshot, never the mutable request.
        var acquisition = this._reservations.TryAcquire(PartitionKey.Resolve(this._root, rules, request), cancellationToken);
        return acquisition.TryGetValue(out RateLimitRejection rejection) && acquisition.RejectedScope is int index
            ? new ConcurrencyAcquisition(rejection, index, PartitionKey.Depth(rules, index))
            : acquisition;
    }
}
