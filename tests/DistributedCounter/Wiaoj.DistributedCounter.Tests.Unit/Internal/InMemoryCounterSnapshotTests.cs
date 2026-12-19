using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Internal.Memory;

namespace Wiaoj.DistributedCounter.Tests.Unit.Internal;

public sealed class InMemoryCounterSnapshotTests {
    private static readonly CounterKey Available = new("available");
    private static readonly CounterKey Reserved = new("reserved");
    private static readonly CounterKey Zero = new("zero");
    private static readonly CounterKey Expired = new("expired");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PreservesInputOrderAndDistinguishesStoredZeroFromMissingOrExpired() {
        FakeTimeProvider clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        await storage.SetAsync(Zero, 0, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Available, 7, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Expired, 3, CounterExpiry.FromSeconds(1), Ct);
        clock.Advance(TimeSpan.FromSeconds(1));

        CounterKey[] keys = [Reserved, Zero, Expired, Available];
        CounterValue?[] output = [9, 9, 9, 9, 100];
        Assert.Equal(CounterSnapshotStatus.Captured, await storage.TryReadSnapshotAsync(keys, output, Ct));
        Assert.Equal(new CounterValue?[] { null, new CounterValue(0), null, new CounterValue(7), new CounterValue(100) }, output);

        CounterValue[] ordinary = new CounterValue[4];
        await storage.GetManyAsync(keys.AsMemory(), ordinary, Ct);
        Assert.Equal(new CounterValue[] { 0, 0, 0, 7 }, ordinary);
    }

    [Fact]
    public async Task BoundsAliasesShortOutputAndCancellationNeverPublishResults() {
        using var storage = new InMemoryCounterStorage();
        CounterValue?[] output = [new CounterValue(100), new CounterValue(101)];
        CounterKey[] keys = [Available, Reserved];
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.TryReadSnapshotAsync(new CounterKey[] { Available, new(" available ") }, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.TryReadSnapshotAsync(new CounterKey[] { default }, output, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            storage.TryReadSnapshotAsync(keys, output.AsMemory(0, 1), Ct).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            storage.TryReadSnapshotAsync(keys, output, new CancellationToken(true)).AsTask());
        Assert.Equal(CounterSnapshotStatus.Captured,
            await storage.TryReadSnapshotAsync(ReadOnlyMemory<CounterKey>.Empty, output, Ct));
        Assert.Equal(new CounterValue?[] { new CounterValue(100), new CounterValue(101) }, output);

        CounterKey[] maximum = Enumerable.Range(0, IConsistentCounterReadStorage.MaxKeys)
            .Select(i => new CounterKey($"key-{i}")).ToArray();
        var slots = new CounterValue?[maximum.Length];
        Assert.Equal(CounterSnapshotStatus.Captured, await storage.TryReadSnapshotAsync(maximum, slots, Ct));
        Assert.All(slots, value => Assert.Null(value));
        CounterKey[] overLimit = [.. maximum, new("extra")];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            storage.TryReadSnapshotAsync(overLimit, new CounterValue?[overLimit.Length], Ct).AsTask());
    }

    [Fact]
    public async Task ReentrantClockPublicationInvalidatesEarlierTimeSample() {
        CallbackClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        await storage.SetAsync(Available, 2, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Reserved, 3, CounterExpiry.FromSeconds(1), Ct);
        clock.OnNextSample(() => {
            clock.Advance(TimeSpan.FromSeconds(2));
            storage.SetAsync(Available, 7, CounterExpiry.Infinite, Ct).GetAwaiter().GetResult();
        });

        CounterValue?[] output = new CounterValue?[2];
        Assert.Equal(CounterSnapshotStatus.Captured,
            await storage.TryReadSnapshotAsync(new CounterKey[] { Available, Reserved }, output, Ct));
        Assert.Equal(new CounterValue?[] { new CounterValue(7), null }, output);
    }

    [Fact]
    public async Task OverlappingLegacyPerItemBatchRestartsTheClockAndValueObservationTogether() {
        CallbackClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        await storage.SetAsync(Available, 2, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Reserved, 3, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Expired, 9, CounterExpiry.FromSeconds(1), Ct);
        var sampling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.OnNextSample(() => {
            sampling.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
        });

        CounterKey[] keys = [Available, Reserved, Expired];
        CounterValue?[] output = new CounterValue?[3];
        Task<CounterSnapshotStatus> pending = Task.Run(
            async () => await storage.TryReadSnapshotAsync(keys, output, Ct), Ct);
        Exception? primaryFailure = null;
        try {
            await sampling.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            CounterUpdate[] updates = [
                new(Available, 1, CounterExpiry.Infinite), new(Reserved, 2, CounterExpiry.Infinite)
            ];
            CounterBatchOutcome[] outcomes = new CounterBatchOutcome[2];
            await storage.BatchIncrementWithOutcomesAsync(updates, outcomes, Ct);
            Assert.All(outcomes, item => Assert.Equal(CounterBatchOutcomeStatus.Applied, item.Status));
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        catch(Exception error) {
            primaryFailure = error;
            throw;
        }
        finally {
            release.TrySetResult();
            if(primaryFailure is not null) {
                try {
                    await pending.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch(Exception joinError) {
                    primaryFailure.Data["Joining released snapshot"] = joinError;
                }
            }
        }

        Assert.Equal(CounterSnapshotStatus.Captured, await pending.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(new CounterValue?[] { new CounterValue(3), new CounterValue(5), null }, output);
    }

    [Fact]
    public async Task CancellationDuringClockObservationLeavesEntireDestinationUntouched() {
        CallbackClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        await storage.SetAsync(Available, 2, CounterExpiry.Infinite, Ct);
        using CancellationTokenSource local = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        clock.OnNextSample(local.Cancel);

        CounterKey[] keys = [Available, Reserved];
        CounterValue?[] output = [new CounterValue(101), new CounterValue(102), new CounterValue(103)];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            storage.TryReadSnapshotAsync(keys, output, local.Token).AsTask());
        Assert.Equal(new CounterValue?[] { new CounterValue(101), new CounterValue(102), new CounterValue(103) }, output);
    }

    [Fact]
    public async Task RepeatedCompetingPublicationsReturnContendedWithoutPartialOutput() {
        CallbackClock clock = new();
        using var storage = new InMemoryCounterStorage(clock);
        int attempts = 0;
        void Interfere() {
            attempts++;
            storage.AtomicIncrementAsync(Available, 1, CounterExpiry.Infinite, Ct).GetAwaiter().GetResult();
            clock.OnNextSample(Interfere);
        }
        clock.OnNextSample(Interfere);

        CounterValue?[] output = [new CounterValue(101), new CounterValue(102)];
        var state = await storage.TryReadSnapshotAsync(new CounterKey[] { Available, Reserved }, output, Ct);
        Assert.Equal(CounterSnapshotStatus.Contended, state);
        Assert.Equal(8, attempts);
        Assert.Equal(new CounterValue?[] { new CounterValue(101), new CounterValue(102) }, output);
    }

    [Fact]
    public async Task SeparateReadsReallyTearWhileSnapshotsConserveOppositeTransfers() {
        using var storage = new InMemoryCounterStorage();
        const long Units = 20;
        CounterKey[] keys = [Available, Reserved];
        await storage.SetAsync(Available, Units, CounterExpiry.Infinite, Ct);
        await storage.SetAsync(Reserved, Units, CounterExpiry.Infinite, Ct);
        CounterValue stale = await storage.GetAsync(Available, Ct);
        var first = await storage.TryTransferAsync(CounterTransfer.Create(Available, Reserved, 1, 0, null, CounterExpiry.Infinite),
            new CounterValue[2], Ct);
        Assert.True(first.IsCommitted);
        CounterValue fresh = await storage.GetAsync(Reserved, Ct);
        Assert.Equal(Units * 2 + 1, stale.Value + fresh.Value);

        int firstWrites = 0;
        using var start = new SemaphoreSlim(0, 3);
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task MoveAsync(CounterKey source, CounterKey target) {
            await start.WaitAsync(Ct);
            CounterValue[] result = new CounterValue[2];
            for(int i = 0; i < 16; i++) {
                await Task.Yield();
                var transfer = await storage.TryTransferAsync(
                    CounterTransfer.Create(source, target, 1, 0, Units * 2, CounterExpiry.Infinite), result, Ct);
                Assert.True(transfer.IsCommitted);
                if(i == 0) {
                    if(Interlocked.Increment(ref firstWrites) == 2) admitted.TrySetResult();
                    await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                }
            }
        }
        async Task ObserveAsync() {
            await start.WaitAsync(Ct);
            CounterValue?[] result = new CounterValue?[2];
            await admitted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            try {
                Assert.Equal(CounterSnapshotStatus.Captured, await storage.TryReadSnapshotAsync(keys, result, Ct));
                AssertTotal(result);
            }
            finally {
                firstRead.TrySetResult();
            }
            for(int i = 0; i < 40; i++) {
                await Task.Yield();
                if(await storage.TryReadSnapshotAsync(keys, result, Ct) is CounterSnapshotStatus.Captured)
                    AssertTotal(result);
            }
        }

        Task left = MoveAsync(Available, Reserved);
        Task right = MoveAsync(Reserved, Available);
        Task reader = ObserveAsync();
        start.Release(3);
        await Task.WhenAll(left, right, reader);
        CounterValue?[] final = new CounterValue?[2];
        Assert.Equal(CounterSnapshotStatus.Captured, await storage.TryReadSnapshotAsync(keys, final, Ct));
        Assert.Equal(new CounterValue?[] { new CounterValue(Units - 1), new CounterValue(Units + 1) }, final);

        static void AssertTotal(CounterValue?[] result) {
            Assert.True(result[0].HasValue && result[1].HasValue);
            Assert.Equal(Units * 2, result[0].GetValueOrDefault().Value + result[1].GetValueOrDefault().Value);
        }
    }

    private sealed class CallbackClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private Action? _onNextSample;

        public void OnNextSample(Action action) => Interlocked.Exchange(ref this._onNextSample, action);
        public void Advance(TimeSpan time) => this._clock.Advance(time);

        public override DateTimeOffset GetUtcNow() {
            DateTimeOffset now = this._clock.GetUtcNow();
            Interlocked.Exchange(ref this._onNextSample, null)?.Invoke();
            return now;
        }
    }
}
