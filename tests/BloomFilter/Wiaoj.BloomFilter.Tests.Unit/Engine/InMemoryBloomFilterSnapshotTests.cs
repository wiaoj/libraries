using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IO;
using Wiaoj.BloomFilter.Engine;
using Wiaoj.BloomFilter.Testing;

namespace Wiaoj.BloomFilter.Tests.Unit.Engine;

public sealed class InMemoryBloomFilterSnapshotTests {
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uncommitted_snapshot_stays_dirty_and_is_retried(bool throws) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        TestStorage storage = new((attempt, _) => attempt == 1
            ? throws ? Task.FromException<bool>(new IOException("Injected write failure.")) : Task.FromResult(false)
            : Task.FromResult(true));
        var (config, context) = Fixture(storage, clock);
        using InMemoryBloomFilter filter = new(config, context);
        DateTimeOffset previousSave = filter.LastSavedAt;
        clock.Advance(TimeSpan.FromMinutes(1));
        filter.Add("not-yet-persisted");

        if(throws) {
            await Assert.ThrowsAsync<IOException>(() => filter.SaveAsync(ct).AsTask());
        } else {
            await filter.SaveAsync(ct);
        }

        Assert.True(filter.IsDirty);
        Assert.Equal(previousSave, filter.LastSavedAt);
        Assert.False(storage.Exists(config.Name));

        await filter.SaveAsync(ct);

        Assert.Equal(2, storage.Attempts);
        Assert.False(filter.IsDirty);
        Assert.Equal(clock.GetUtcNow(), filter.LastSavedAt);
        using InMemoryBloomFilter loaded = new(config, context);
        await loaded.ReloadAsync(ct);
        Assert.True(loaded.Contains("not-yet-persisted"));
    }

    [Fact]
    public async Task Queued_save_retries_a_snapshot_that_was_not_committed() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestStorage storage = new(async (attempt, token) => {
            if(attempt == 1) {
                started.SetResult();
                await release.Task.WaitAsync(GateTimeout, token);
                return false;
            }
            return true;
        });
        var (config, context) = Fixture(storage);
        using InMemoryBloomFilter filter = new(config, context);
        filter.Add("original");
        Task first = filter.SaveAsync(ct).AsTask();
        Task second = Task.CompletedTask;
        bool wasWaiting;
        try {
            await started.Task.WaitAsync(GateTimeout, ct);
            second = filter.SaveAsync(ct).AsTask();
            wasWaiting = !second.IsCompleted;
        }
        finally {
            release.TrySetResult();
            await Task.WhenAll(first, second).WaitAsync(GateTimeout, ct);
        }

        Assert.True(wasWaiting);
        Assert.Equal(2, storage.Attempts);
        Assert.False(filter.IsDirty);
        using InMemoryBloomFilter loaded = new(config, context);
        await loaded.ReloadAsync(ct);
        Assert.True(loaded.Contains("original"));
    }

    [Fact]
    public async Task Writes_during_storage_IO_stay_out_of_the_captured_snapshot_and_remain_dirty() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TestStorage storage = new(async (attempt, token) => {
            if(attempt == 1) {
                started.SetResult();
                await release.Task.WaitAsync(GateTimeout, token);
            }
            return true;
        });
        var (config, context) = Fixture(storage);
        using InMemoryBloomFilter filter = new(config, context);
        filter.Add("before-snapshot");
        long originalBits = filter.GetPopCount();
        Task saving = filter.SaveAsync(ct).AsTask();
        try {
            await started.Task.WaitAsync(GateTimeout, ct);
            await Task.Run(() => filter.Add("during-storage-IO"), ct).WaitAsync(GateTimeout, ct);
        }
        finally {
            release.TrySetResult();
            await saving.WaitAsync(GateTimeout, ct);
        }

        Assert.True(filter.IsDirty);
        Assert.True(filter.GetPopCount() > originalBits);
        using InMemoryBloomFilter loaded = new(config, context);
        await loaded.ReloadAsync(ct);
        Assert.Equal(originalBits, loaded.GetPopCount());
        Assert.True(loaded.Contains("before-snapshot"));

        await filter.SaveAsync(ct);
        await loaded.ReloadAsync(ct);
        Assert.Equal(filter.GetPopCount(), loaded.GetPopCount());
        Assert.True(loaded.Contains("during-storage-IO"));
    }

    private static (BloomFilterConfiguration, BloomFilterContext) Fixture(IBloomFilterStorage storage,
        TimeProvider? timeProvider = null) {
        BloomFilterConfigurationFactory factory = new();
        BloomFilterConfiguration config = factory.Create(FilterName.Parse("snapshot-test"), 10_000, 0.01);
        return (config, new BloomFilterContext(storage, new RecyclableMemoryStreamManager(), NullLogger.Instance,
            new BloomFilterOptions(), timeProvider ?? TimeProvider.System, factory));
    }

    private sealed class TestStorage(Func<int, CancellationToken, Task<bool>> beforeCommit) : IBloomFilterStorage {
        private readonly FakeBloomFilterStorage _inner = new();
        private int _attempts;

        public int Attempts => Volatile.Read(ref this._attempts);
        public bool Exists(FilterName name) => this._inner.Exists(name);

        public async Task<bool> SaveAsync(FilterName name, BloomFilterConfiguration config, Stream snapshot,
            CancellationToken ct = default) {
            if(!await beforeCommit(Interlocked.Increment(ref this._attempts), ct)) return false;
            return await this._inner.SaveAsync(name, config, snapshot, ct);
        }

        public ValueTask<(BloomFilterConfiguration? Config, Stream DataStream)?> LoadStreamAsync(FilterName name,
            CancellationToken ct = default) => this._inner.LoadStreamAsync(name, ct);
        public Task DeleteAsync(FilterName name, CancellationToken ct = default) => this._inner.DeleteAsync(name, ct);
    }
}
