using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "BoundedSlidingWindowLog")]
public sealed class BoundedSlidingWindowLogTests(ITestOutputHelper output) {
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Repeat(int times, Func<Task> test) {
        for(int iteration = 0; iteration < times; iteration++) {
            await test();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BoundMustBePositive(int bound) {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SlidingWindowLogRateLimiter(1, Window, bound));
    }

    [Fact]
    public async Task CapacityDenialDoesNotEvictAnUnexpiredLogOrInferARetryAtTheBoundary() {
        FakeTimeProvider clock = new();
        SlidingWindowLogRateLimiter limiter = new(3, Window, 1, clock);
        Assert.Equal(1, (await limiter.TryAcquireAsync("held", 2, Ct)).Remaining);
        var oversized = await limiter.TryAcquireAsync("too-large", 4, Ct);
        Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, oversized.RejectionReason);
        var saturated = await limiter.TryAcquireAsync("new", 1, Ct);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, saturated.RejectionReason);
        Assert.Null(saturated.RetryAfter);
        Assert.Null(saturated.Remaining);
        Assert.Equal(1, limiter.TrackedKeyCount);
        Assert.Equal(0, (await limiter.TryAcquireAsync("held", 1, Ct)).Remaining);

        clock.Advance(Window);
        Assert.Equal(1, limiter.TrackedKeyCount);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await limiter.TryAcquireAsync("held", 1, Ct)).RejectionReason);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, (await limiter.TryAcquireAsync("new", 1, Ct)).RejectionReason);

        // Inclusive boundary above; the next completed periodic sweep can safely free the slot.
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(0, limiter.TrackedKeyCount);
        Assert.True((await limiter.TryAcquireAsync("new", 3, Ct)).IsAllowed);
        Assert.Equal(1, limiter.TrackedKeyCount);
    }

    [Fact]
    public Task ConcurrentIdentityChurnCannotOutrunTheKeyBound() =>
        Repeat(50, ConcurrentIdentityChurnCannotOutrunTheKeyBound_Once);

    private async Task ConcurrentIdentityChurnCannotOutrunTheKeyBound_Once() {
        const int bound = 32;
        const int clients = 512;
        FakeTimeProvider clock = new();
        SlidingWindowLogRateLimiter limiter = new(1, Window, bound, clock);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<(string Key, RateLimitDecision Decision)>[] callers = [
            .. Enumerable.Range(0, clients).Select(i => Task.Run(async () => {
                await start.Task.WaitAsync(Ct);
                string key = $"tenant-{i}";
                return (key, await limiter.TryAcquireAsync(key, 1, Ct));
            }, Ct))
        ];
        start.SetResult();
        var decisions = await Task.WhenAll(callers);
        Assert.Equal(bound, decisions.Count(item => item.Decision.IsAllowed));
        Assert.Equal(clients - bound, decisions.Count(item =>
            item.Decision.RejectionReason == RateLimitRejectionReason.PartitionLimitReached));
        Assert.Equal(bound, limiter.TrackedKeyCount);
        foreach(var item in decisions.Where(item => item.Decision.IsAllowed))
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await limiter.TryAcquireAsync(item.Key, 1, Ct)).RejectionReason);
        clock.Advance(Window + TimeSpan.FromSeconds(3));
        Assert.Equal(0, limiter.TrackedKeyCount);
    }

    [Fact]
    public async Task NamedBoundReportsSaturationAndPruningWithNoIdentityTags() {
        const string policy = "fixture-bounded-log";
        const string held = "fixture-private-held";
        const string refused = "fixture-private-refused";
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseSlidingWindowLog(2, Window, maxTrackedKeys: 1)));
        using var provider = services.BuildServiceProvider();
        using MeterListener listener = new();
        ConcurrentQueue<(string Outcome, long Count)> observed = new();
        listener.InstrumentPublished = (instrument, owner) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting" && instrument.Name == "rate_limit.partition.events")
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) => {
            var snapshot = tags.ToArray();
            if(!snapshot.Any(tag => tag.Key == "rate_limit.policy" && Equals(tag.Value, policy))) return;
            Assert.DoesNotContain(snapshot, tag => Equals(tag.Value, held) || Equals(tag.Value, refused));
            string outcome = Assert.IsType<string>(snapshot.Single(tag => tag.Key == "rate_limit.outcome").Value);
            observed.Enqueue((outcome, count));
        });
        listener.Start();

        var algorithm = provider.GetRequiredService<IRateLimiter>().GetPolicy(policy);
        Assert.True((await algorithm.TryAcquireAsync(held, 2, Ct)).IsAllowed);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, (await algorithm.TryAcquireAsync(refused, 1, Ct)).RejectionReason);
        clock.Advance(Window + TimeSpan.FromSeconds(3));

        Assert.Contains(("saturated", 1L), observed);
        Assert.Contains(("pruned", 1L), observed);
    }

    [Fact]
    public async Task ChurnSmokeReportsRetainedKeysAndAllocationWithoutPerformanceThresholds() {
        const int requests = 4096;
        const int bound = 64;
        var keys = Enumerable.Range(0, requests).Select(i => $"probe-{i}").ToArray();
        var cap = await Measure(bound);
        var legacy = await Measure(null);
        Assert.Equal((bound, 0), (cap.Live, cap.Idle));
        Assert.Equal((requests, 0), (legacy.Live, legacy.Idle));
        output.WriteLine($"Bounded/legacy live keys: {cap.Live}/{legacy.Live}; idle: {cap.Idle}/{legacy.Idle}.");
        output.WriteLine($"Sequential request-loop allocated bytes (current thread): {cap.Allocated}/{legacy.Allocated}.");
        output.WriteLine($"Controlled-clock completed cleanup: {cap.CleanupMs:F3}/{legacy.CleanupMs:F3} ms; smoke observations only.");

        async Task<(int Live, int Idle, long Allocated, double CleanupMs)> Measure(int? limit) {
            FakeTimeProvider clock = new();
            var limiter = limit is int max ? new SlidingWindowLogRateLimiter(1, Window, max, clock)
                : new SlidingWindowLogRateLimiter(1, Window, clock);
            long before = GC.GetAllocatedBytesForCurrentThread();
            foreach(string key in keys) await limiter.TryAcquireAsync(key, 1, Ct);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            int live = limiter.TrackedKeyCount;
            // At most 256 scanned entries per tick; advance several bounded batches.
            long started = Stopwatch.GetTimestamp();
            clock.Advance(Window + TimeSpan.FromSeconds(3));
            for(int i = 0; i <= requests / 256; i++) clock.Advance(TimeSpan.FromSeconds(3));
            return (live, limiter.TrackedKeyCount, allocated, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }
}
