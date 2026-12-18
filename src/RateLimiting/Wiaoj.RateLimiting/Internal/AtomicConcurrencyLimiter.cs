namespace Wiaoj.RateLimiting.Internal;

internal sealed record ConcurrencySettings(int Permits, int MaxActiveKeys);

internal sealed class AtomicConcurrencyLimiter<TRequest>(
    string name, PartitionRule<TRequest, ConcurrencySettings>[] rules) : IConcurrencyLimiter<TRequest> where TRequest : notnull {
    private readonly string _root = PartitionKey.Root(name);
    private readonly ConcurrencyReservations _reservations = new(rules.Select(r => r.Settings));

    public ConcurrencyAcquisition TryAcquire(TRequest request, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // No user code runs under the gate. The permit retains this snapshot, never the mutable request.
        var acquisition = this._reservations.TryAcquire(PartitionKey.Resolve(this._root, rules, request), cancellationToken);
        return acquisition.TryGetValue(out RateLimitRejection rejection) && acquisition.RejectedScope is int index
            ? new ConcurrencyAcquisition(rejection, index, PartitionKey.Depth(rules, index))
            : acquisition;
    }
}

// Mixed and concurrency-only policies share the same all-or-none critical section.
// The caller resolves a single immutable key snapshot before entering it.
internal sealed class ConcurrencyReservations(IEnumerable<ConcurrencySettings?> limits) {
    private readonly Lock _gate = new();
    private readonly Scope[] _scopes = limits.Select((limit, index) => (limit, index))
        .Where(pair => pair.limit is not null)
        .Select(pair => new Scope(pair.index, pair.limit!)).ToArray();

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

    private void ReleaseUnderLock(string?[] keys, int count) {
        for(int i = count - 1; i >= 0; i--) {
            Scope scope = this._scopes[i];
            if(keys[scope.Index] is not { } key) continue;
            int remaining = scope.Counts[key] - 1;
            if(remaining == 0) scope.Counts.Remove(key);
            else scope.Counts[key] = remaining;
        }
    }

    private sealed class Scope(int index, ConcurrencySettings limit) {
        internal int Index { get; } = index;
        internal ConcurrencySettings Limit { get; } = limit;
        internal Dictionary<string, int> Counts { get; } = new(StringComparer.Ordinal);
    }

    private sealed class Permit(ConcurrencyReservations owner, string?[] keys) : IConcurrencyPermit {
        private ConcurrencyReservations? _owner = owner;

        public void Dispose() {
            var current = Interlocked.Exchange(ref this._owner, null);
            if(current is null) return;
            lock(current._gate) current.ReleaseUnderLock(keys, current._scopes.Length);
        }
    }
}
