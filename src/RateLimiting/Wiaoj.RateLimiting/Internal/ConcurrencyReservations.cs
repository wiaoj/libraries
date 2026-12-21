namespace Wiaoj.RateLimiting.Internal;

/// <summary>
/// All-or-none local concurrency reservation across the scopes of one policy tree.
/// </summary>
/// <remarks>
/// Mixed and concurrency-only policies share the same critical section. The caller resolves a
/// single immutable key snapshot before entering it, and no user code runs under the gate.
/// </remarks>
internal sealed class ConcurrencyReservations(IEnumerable<ConcurrencySettings?> limits) {
    private readonly Lock _gate = new();
    private readonly Scope[] _scopes = limits.Select((limit, index) => (limit, index))
        .Where(pair => pair.limit is not null)
        .Select(pair => new Scope(pair.index, pair.limit!)).ToArray();

    /// <summary>Reserves one permit in every active scope, or none of them.</summary>
    /// <param name="keys">Resolved key per rule index; null means the rule is inactive.</param>
    /// <param name="cancellationToken">Cancels before any count is changed.</param>
    /// <returns>The permit, or the first scope that refused.</returns>
    internal ConcurrencyAcquisition TryAcquire(string?[] keys, CancellationToken cancellationToken) {
        lock(this._gate) {
            cancellationToken.ThrowIfCancellationRequested();
            foreach(Scope scope in this._scopes) {
                if(keys[scope.Index] is not { } key) continue;
                int active = scope.Counts.GetValueOrDefault(key);
                if(active >= scope.Limit.Permits) {
                    return new(new RateLimitRejection(RateLimitRejectionReason.ConcurrencyLimitReached, remaining: 0), scope.Index);
                }
                if(active == 0 && scope.Counts.Count >= scope.Limit.MaxActiveKeys) {
                    return new(new RateLimitRejection(RateLimitRejectionReason.PartitionLimitReached), scope.Index);
                }
            }

            Permit permit = new(this, keys);
            int visited = 0;
            try {
                foreach(Scope scope in this._scopes) {
                    if(keys[scope.Index] is { } key) {
                        scope.Counts[key] = scope.Counts.GetValueOrDefault(key) + 1;
                    }
                    visited++;
                }
                return new ConcurrencyAcquisition(permit);
            }
            catch {
                ReleaseUnderLock(keys, visited);
                throw;
            }
        }
    }

    /// <summary>Releases every scope reserved for the permit's key snapshot.</summary>
    /// <param name="keys">Resolved key per rule index at grant time.</param>
    internal void Release(string?[] keys) {
        lock(this._gate) ReleaseUnderLock(keys, this._scopes.Length);
    }

    /// <summary>Releases the first <paramref name="count"/> scopes in reverse order. Caller holds the gate.</summary>
    /// <param name="keys">Resolved key per rule index.</param>
    /// <param name="count">Number of scopes that were visited.</param>
    private void ReleaseUnderLock(string?[] keys, int count) {
        for(int i = count - 1; i >= 0; i--) {
            Scope scope = this._scopes[i];
            if(keys[scope.Index] is not { } key) continue;
            int remaining = scope.Counts[key] - 1;
            if(remaining == 0) scope.Counts.Remove(key);
            else scope.Counts[key] = remaining;
        }
    }
}
