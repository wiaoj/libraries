namespace Wiaoj.RateLimiting.Internal;

internal sealed record ConcurrencySettings(int Permits, int MaxActiveKeys);

internal sealed class AtomicConcurrencyLimiter<TRequest>(
    string name, PartitionRule<TRequest, ConcurrencySettings>[] rules) : IConcurrencyLimiter<TRequest> where TRequest : notnull {
    private readonly Lock _gate = new();
    private readonly string _root = PartitionKey.Root(name);
    private readonly Scope[] _scopes = rules.Select((rule, index) => (rule, index))
        .Where(pair => pair.rule.Settings is not null)
        .Select(pair => new Scope(pair.index, pair.rule.Settings!)).ToArray();

    public ConcurrencyAcquisition TryAcquire(TRequest request, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        // No user code runs under the gate. The permit retains this snapshot, never the mutable request.
        string?[] keys = PartitionKey.Resolve(this._root, rules, request);
        lock(this._gate) {
            cancellationToken.ThrowIfCancellationRequested();
            foreach(Scope scope in this._scopes) {
                if(keys[scope.Index] is not { } key) continue;
                int active = scope.Counts.GetValueOrDefault(key);
                if(active >= scope.Limit.Permits) {
                    return new RateLimitRejection(RateLimitRejectionReason.ConcurrencyLimitReached, remaining: 0);
                }
                if(active == 0 && scope.Counts.Count >= scope.Limit.MaxActiveKeys) {
                    return new RateLimitRejection(RateLimitRejectionReason.PartitionLimitReached);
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

    private sealed class Permit(AtomicConcurrencyLimiter<TRequest> owner, string?[] keys) : IConcurrencyPermit {
        private AtomicConcurrencyLimiter<TRequest>? _owner = owner;

        public void Dispose() {
            var current = Interlocked.Exchange(ref this._owner, null);
            if(current is null) return;
            lock(current._gate) current.ReleaseUnderLock(keys, current._scopes.Length);
        }
    }
}
