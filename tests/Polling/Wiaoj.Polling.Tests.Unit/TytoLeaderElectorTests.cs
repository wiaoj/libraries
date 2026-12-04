using Microsoft.Extensions.DependencyInjection;
using Tyto.Locking;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class TytoLeaderElectorTests {
    [Fact]
    public async Task AdapterAcquiresReleasesAndForwardsLoss() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var handle = new FakeHandle();
        var manager = new RecordingManager { Handle = handle };
        await using var h = PollingTestHarness.Create(p => p.UseTytoLeaderElector(),
            s => s.AddSingleton<IDistributedLockManager>(manager));
        ILeaderElector elector = h.Services.GetRequiredService<ILeaderElector>();
        TimeSpan ttl = TimeSpan.FromSeconds(8);
        var lease = Assert.IsAssignableFrom<ILeaderLease>(await elector.TryAcquireAsync("poller:test", ttl, ct));
        Assert.Equal("poller:test", manager.Resource.ToString());
        Assert.Equal(ttl, manager.Ttl);
        Assert.Equal(ct, manager.Token);
        Assert.True(manager.Options?.AutoExtendLease);
        Assert.Equal(handle.LockLostToken, lease.LockLostToken);
        Assert.True(await lease.RenewAsync(ct));
        handle.Lose();
        Assert.True(lease.LockLostToken.IsCancellationRequested);
        Assert.False(await lease.RenewAsync(ct));
        await lease.DisposeAsync();
        await lease.DisposeAsync();
        Assert.Equal(1, handle.ReleaseCount);

        manager.Handle = null;
        Assert.Null(await elector.TryAcquireAsync("poller:test", ttl, ct));
    }

    private sealed class RecordingManager : IDistributedLockManager {
        public IAsyncLockHandle? Handle { get; set; }
        public ResourceKey Resource { get; private set; }
        public TimeSpan Ttl { get; private set; }
        public CancellationToken Token { get; private set; }
        public LockAcquisitionOptions? Options { get; private set; }

        public Task<IAsyncLockHandle?> TryAcquireAsync(ResourceKey resource, TimeSpan leaseDuration,
            CancellationToken cancellationToken) => TryAcquireAsync(resource, leaseDuration, null, cancellationToken);

        public Task<IAsyncLockHandle?> TryAcquireAsync(ResourceKey resource, TimeSpan leaseDuration,
            LockAcquisitionOptions? options, CancellationToken cancellationToken) {
            Resource = resource;
            Ttl = leaseDuration;
            Token = cancellationToken;
            Options = options;
            return Task.FromResult(Handle);
        }
    }

    private sealed class FakeHandle : IAsyncLockHandle, IDisposable {
        private readonly CancellationTokenSource _lost = new();
        public ResourceKey Resource => "poller:test";
        public LockId LockId => default;
        public FencingToken FencingToken => default;
        public CancellationToken LockLostToken => _lost.Token;
        public int ReleaseCount { get; private set; }

        public void Lose() => _lost.Cancel();

        public ValueTask DisposeAsync() {
            ReleaseCount++;
            return ValueTask.CompletedTask;
        }

        public void Dispose() => _lost.Dispose();
    }
}
