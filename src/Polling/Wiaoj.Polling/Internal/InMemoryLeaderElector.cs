using System.Collections.Concurrent;

namespace Wiaoj.Polling.Internal;

/// <summary>
/// Default single-process leader elector (TTL is ignored).
/// Register a distributed <see cref="ILeaderElector"/> when running multiple instances.
/// </summary>
internal sealed class InMemoryLeaderElector : ILeaderElector {
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public ValueTask<ILeaderLease?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct) {
        SemaphoreSlim sem = _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        ILeaderLease? lease = sem.Wait(0, ct) ? new Lease(sem) : null;
        return ValueTask.FromResult(lease);
    }

    private sealed class Lease(SemaphoreSlim sem) : ILeaderLease {
        private int _released;

        public ValueTask<bool> RenewAsync(CancellationToken ct) {
            return ValueTask.FromResult(Volatile.Read(ref _released) == 0);
        }

        public ValueTask DisposeAsync() {
            if(Interlocked.Exchange(ref _released, 1) == 0) sem.Release();
            return ValueTask.CompletedTask;
        }
    }
}
