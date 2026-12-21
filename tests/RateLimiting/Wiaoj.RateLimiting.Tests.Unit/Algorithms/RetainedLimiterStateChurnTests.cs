using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "RetainedStateChurn")]
public sealed class RetainedLimiterStateChurnTests(ITestOutputHelper output) {
    private const int KeysPerWave = 2048;
    private const int TrackingLimit = 96;
    private const int Waves = 3;
    private static readonly TimeSpan Unit = TimeSpan.FromSeconds(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundedAndLegacyStandaloneOccupancyUnderRepeatedColdBursts(bool useQueue) {
        var bounded = await Exercise(useQueue, bounded: true);
        var legacy = await Exercise(useQueue, bounded: false);

        for(int wave = 0; wave < Waves; wave++) {
            Assert.Equal(TrackingLimit, bounded[wave].Live);
            Assert.Equal(0, bounded[wave].Idle);
            Assert.Equal(TrackingLimit, bounded[wave].Reclaimed);
            Assert.Equal(useQueue ? 2 : 1, bounded[wave].NonemptyPasses);
            Assert.True(bounded[wave].RetainedBytes < legacy[wave].RetainedBytes,
                $"wave {wave + 1}: bounded {bounded[wave].RetainedBytes} B should retain less than legacy {legacy[wave].RetainedBytes} B");

            int totalLegacyKeys = (wave + 1) * KeysPerWave;
            Assert.Equal(totalLegacyKeys, legacy[wave].Live);
            Assert.Equal(totalLegacyKeys, legacy[wave].Idle);
            Assert.Equal(0, legacy[wave].Reclaimed);
            Assert.Equal(0, legacy[wave].NonemptyPasses);
        }

        string mode = useQueue ? "LeakyQueue" : "TokenBucket";
        output.WriteLine($"{mode}: {Waves} bursts of {KeysPerWave} distinct keys; bounded vs legacy below.");
        for(int wave = 0; wave < Waves; wave++) {
            var cap = bounded[wave];
            var uncapped = legacy[wave];
            output.WriteLine($"wave={wave + 1} live={cap.Live}/{uncapped.Live} idle={cap.Idle}/{uncapped.Idle} " +
                $"reclaimed={cap.Reclaimed}/{uncapped.Reclaimed} nonempty-passes={cap.NonemptyPasses}/{uncapped.NonemptyPasses} " +
                $"retained-bytes={cap.RetainedBytes}/{uncapped.RetainedBytes}");
        }
    }

    private static async Task<Wave[]> Exercise(bool useQueue, bool bounded) {
        FakeTimeProvider clock = new();
        var mode = Create(useQueue, bounded, clock);
        Wave[] observations = new Wave[Waves];
        long baseline = GC.GetTotalMemory(forceFullCollection: true);

        for(int wave = 0; wave < Waves; wave++) {
            string first = $"wave-{wave}/key-0";
            int admitted = 0;
            for(int i = 0; i < KeysPerWave; i++) {
                var result = await mode.Algorithm.TryAcquireAsync($"wave-{wave}/key-{i}", 1, Ct);
                if(result.IsAllowed) {
                    admitted++;
                }
                else {
                    Assert.True(bounded);
                    Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, result.RejectionReason);
                }
            }

            Assert.Equal(bounded ? TrackingLimit : KeysPerWave, admitted);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded,
                (await mode.Algorithm.TryAcquireAsync(first, 1, Ct)).RejectionReason);
            int live = mode.Count();
            clock.Advance(Unit);

            int reclaimed = 0;
            int nonemptyPasses = 0;
            const int maximumPasses = 3;
            for(int pass = 0; pass < maximumPasses; pass++) {
                int removed = mode.Prune();
                if(removed == 0) {
                    break;
                }
                // Reclamation is measured in work completed, not host time or memory bytes.
                reclaimed += removed;
                nonemptyPasses++;
            }
            observations[wave] = new(live, mode.Count(), reclaimed, nonemptyPasses,
                GC.GetTotalMemory(forceFullCollection: true) - baseline);
        }

        return observations;
    }

    private static Mode Create(bool useQueue, bool bounded, FakeTimeProvider clock) {
        if(useQueue) {
            LeakyBucketQueueRateLimiter queue = bounded
                ? new(1, Unit, TrackingLimit, clock)
                : new(1, Unit, clock);
            return new(queue, () => queue.RetainedEntryCount, queue.PruneIdle);
        }

        TokenBucketRateLimiter bucket = bounded
            ? new(1, Unit, TrackingLimit, clock)
            : new(1, Unit, clock);
        return new(bucket, () => bucket.RetainedEntryCount, bucket.PruneIdle);
    }

    [Fact]
    public Task DetachedQueueOccupancyTracksMixedSettlementsThroughColdKeyChurn() =>
        Repeat(50, DetachedQueueOccupancyTracksMixedSettlementsThroughColdKeyChurn_Once);

    private async Task DetachedQueueOccupancyTracksMixedSettlementsThroughColdKeyChurn_Once() {
        FakeTimeProvider clock = new();
        LeakyBucketQueueRateLimiter queue = new(2, Unit + Unit, TrackingLimit, clock);
        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<RateLimitDecision>[] pending = new Task<RateLimitDecision>[TrackingLimit];
        const int half = TrackingLimit / 2;

        for(int i = 0; i < TrackingLimit; i++) {
            string key = $"original-{i}";
            Assert.True((await queue.TryAcquireAsync(key, 1, Ct)).IsAllowed);
            pending[i] = queue.TryAcquireAsync(key, 1, i < half ? canceled.Token : Ct).AsTask();
            Assert.False(pending[i].IsCompleted);
        }
        queue.Reset();

        for(int i = 0; i < KeysPerWave; i++) {
            if(i % (KeysPerWave / 4) == 0) {
                queue.Reset();
            }
            var decision = await queue.TryAcquireAsync($"cold-{i}", 1, Ct);
            Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, decision.RejectionReason);
        }
        Assert.Equal(TrackingLimit, queue.RetainedEntryCount);

        canceled.Cancel();
        foreach(var task in pending.Take(half)) {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(Ct));
        }
        Assert.Equal(half, queue.RetainedEntryCount);

        for(int i = 0; i < half; i++) {
            Assert.True((await queue.TryAcquireAsync($"replacement-{i}", 1, Ct)).IsAllowed);
        }
        Assert.Equal(TrackingLimit, queue.RetainedEntryCount);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, (await queue.TryAcquireAsync("one-extra", 1, Ct)).RejectionReason);
        queue.Reset();
        Assert.Equal(half, queue.RetainedEntryCount);

        clock.Advance(Unit);
        var completed = await Task.WhenAll(pending.Skip(half)).WaitAsync(Ct);
        Assert.All(completed, decision => Assert.True(decision.IsAllowed));
        Assert.Equal(0, queue.RetainedEntryCount);
        Assert.Equal(0, queue.PruneIdle());
        output.WriteLine($"Detached holders: {TrackingLimit} during {KeysPerWave} cold denials, {half} after cancellation, 0 after completion.");
    }

    private sealed record Mode(IRateLimitAlgorithm Algorithm, Func<int> Count, Func<int> Prune);
    private readonly record struct Wave(int Live, int Idle, int Reclaimed, int NonemptyPasses, long RetainedBytes);

    private static async Task Repeat(int times, Func<Task> test) {
        for(int iteration = 0; iteration < times; iteration++) {
            await test();
        }
    }
}
