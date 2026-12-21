namespace Wiaoj.RateLimiting.Internal;

/// <summary>Releases a reserved set of local concurrency slots exactly once.</summary>
/// <param name="owner">Reservations that granted the slots.</param>
/// <param name="keys">Resolved key per rule index at grant time.</param>
internal sealed class Permit(ConcurrencyReservations owner, string?[] keys) : IConcurrencyPermit {
    private ConcurrencyReservations? _owner = owner;

    /// <summary>Returns every reserved slot. Repeated calls do nothing.</summary>
    public void Dispose() {
        var current = Interlocked.Exchange(ref this._owner, null);
        if(current is null) return;
        lock(current.Gate) current.ReleaseUnderLock(keys, current.ScopeCount);
    }
}
