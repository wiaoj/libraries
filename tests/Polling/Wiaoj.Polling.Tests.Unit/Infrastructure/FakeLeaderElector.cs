using System.Collections.Concurrent;

namespace Wiaoj.Polling.Tests.Unit.Infrastructure;

internal sealed class FakeLeaderElector : ILeaderElector {
    private readonly ConcurrentDictionary<string, FakeLease?> _active = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public Func<string, TimeSpan, CancellationToken, Task<ILeaderLease?>>? CustomAcquire { get; set; }
    public int AcquireCalls { get; private set; }

    public ValueTask<ILeaderLease?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct) {
        AcquireCalls++;
        if(CustomAcquire is { } custom)
            return new ValueTask<ILeaderLease?>(custom(key, ttl, ct));

        lock(_gate) {
            if(_active.TryGetValue(key, out FakeLease? current) && current is not null && !current.IsDisposed)
                return ValueTask.FromResult<ILeaderLease?>(null);

            FakeLease lease = null!;
            lease = new(() => {
                lock(_gate) {
                    if(_active.TryGetValue(key, out FakeLease? cur) && ReferenceEquals(cur, lease))
                        _active[key] = null;
                }
            });
            _active[key] = lease;
            return ValueTask.FromResult<ILeaderLease?>(lease);
        }
    }

    public sealed class FakeLease(Action onDispose) : ILeaderLease {
        private readonly CancellationTokenSource _lostCts = new();
        private int _disposed;

        public Func<CancellationToken, ValueTask<bool>>? OnRenew { get; set; }
        public Exception? DisposeError { get; init; }
        public int RenewCalls { get; private set; }
        public bool IsDisposed => Volatile.Read(ref _disposed) == 1;

        public CancellationToken LockLostToken => _lostCts.Token;

        public void TriggerLockLost() {
            _lostCts.Cancel();
        }

        public ValueTask<bool> RenewAsync(CancellationToken ct) {
            RenewCalls++;
            if(OnRenew is { } handler)
                return handler(ct);
            return ValueTask.FromResult(!_lostCts.IsCancellationRequested && !IsDisposed);
        }

        public ValueTask DisposeAsync() {
            if(Interlocked.Exchange(ref _disposed, 1) == 0) {
                onDispose();
                _lostCts.Dispose();
                if(DisposeError is { } error)
                    return ValueTask.FromException(error);
            }
            return ValueTask.CompletedTask;
        }
    }
}
