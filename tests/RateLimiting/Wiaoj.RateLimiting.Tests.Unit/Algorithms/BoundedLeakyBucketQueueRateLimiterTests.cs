using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "BoundedLeakyBucket")]
public sealed class BoundedLeakyBucketQueueRateLimiterTests {
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void TrackingLimitMustBePositive(int limit) {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new LeakyBucketQueueRateLimiter(1, Second, limit));
    }

    [Fact]
    public async Task TrackingCapDoesNotEvictDebtBeforeItsExactDrainTime() {
        FakeTimeProvider clock = new();
        LeakyBucketQueueRateLimiter queue = new(4, TimeSpan.FromSeconds(4), 1, clock);
        Assert.True((await queue.TryAcquireAsync("active", 3, Ct)).IsAllowed);
        clock.Advance(TimeSpan.FromSeconds(3) - TimeSpan.FromTicks(1));
        Assert.Equal(0, queue.PruneIdle());
        AssertSaturated(await queue.TryAcquireAsync("cold", 1, Ct));
        Assert.Equal(1, queue.RetainedEntryCount);

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(1, queue.PruneIdle());
        Assert.True((await queue.TryAcquireAsync("cold", 1, Ct)).IsAllowed);
        Assert.Equal(1, queue.RetainedEntryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingOwnerRemainsCountedEvenAfterDebtDrainsAndRepeatedResets(bool cancel) {
        HeldTimerClock clock = new();
        LeakyBucketQueueRateLimiter queue = new(3, TimeSpan.FromSeconds(3), 1, clock);
        using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Assert.True((await queue.TryAcquireAsync("original", 1, Ct)).IsAllowed);
        Task<RateLimitDecision> pending = queue.TryAcquireAsync("original", 1, canceled.Token).AsTask();
        Assert.False(pending.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(4));

        Assert.False(pending.IsCompleted);
        Assert.Equal(0, queue.PruneIdle());
        AssertSaturated(await queue.TryAcquireAsync("other", 1, Ct));

        for(int reset = 0; reset < 16; reset++) {
            queue.Reset();
            Assert.Equal(1, queue.RetainedEntryCount);
            AssertSaturated(await queue.TryAcquireAsync("original", 1, Ct));
            AssertSaturated(await queue.TryAcquireAsync("other", 1, Ct));
        }

        if(cancel) {
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(Ct));
        }
        clock.ReleaseTimers();
        if(!cancel) {
            Assert.True((await pending.WaitAsync(Ct)).IsAllowed);
        }

        Assert.Equal(0, queue.RetainedEntryCount);
        Assert.True((await queue.TryAcquireAsync("other", 1, Ct)).IsAllowed);
        Assert.Equal(1, queue.RetainedEntryCount);
    }

    [Fact]
    public async Task IdlePassIsBoundedAndEventuallyVisitsEveryIdentity() {
        FakeTimeProvider clock = new();
        int budget = LeakyBucketQueueRateLimiter.MaxPruneExaminations;
        int count = budget * 2 + 1;
        LeakyBucketQueueRateLimiter queue = new(1, Second, count, clock);
        for(int i = 0; i < count; i++) {
            Assert.True((await queue.TryAcquireAsync($"key-{i}", 1, Ct)).IsAllowed);
        }

        AssertSaturated(await queue.TryAcquireAsync("cold", 1, Ct));
        Assert.Equal(count, queue.RetainedEntryCount);
        Assert.Equal(0, queue.PruneIdle());
        clock.Advance(Second);
        Assert.Equal(budget, queue.PruneIdle());
        Assert.Equal(budget, queue.PruneIdle());
        Assert.Equal(1, queue.PruneIdle());
        Assert.Equal(0, queue.PruneIdle());
        Assert.Equal(0, queue.RetainedEntryCount);
    }

    [Fact]
    public async Task SweepCursorReachesIdleEntriesBehindALivePrefix() {
        FakeTimeProvider clock = new();
        int budget = LeakyBucketQueueRateLimiter.MaxPruneExaminations;
        LeakyBucketQueueRateLimiter queue = new(2, TimeSpan.FromSeconds(2), budget + 1, clock);
        for(int i = 0; i < budget; i++) {
            Assert.True((await queue.TryAcquireAsync($"live-{i}", 2, Ct)).IsAllowed);
        }
        Assert.True((await queue.TryAcquireAsync("idle", 1, Ct)).IsAllowed);

        clock.Advance(Second);
        Assert.Equal(0, queue.PruneIdle());
        Assert.Equal(1, queue.PruneIdle());
        Assert.Equal(budget, queue.RetainedEntryCount);
    }

    [Fact]
    public async Task ConcurrentDrainAndReacquisition_NeverEraseAReplacementOrOverbook() {
        for(int round = 0; round < 64; round++) {
            FakeTimeProvider clock = new();
            LeakyBucketQueueRateLimiter queue = new(1, Second, 1, clock);
            Assert.True((await queue.TryAcquireAsync("old", 1, Ct)).IsAllowed);
            clock.Advance(Second);

            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<RateLimitDecision> old = Acquire("old"), other = Acquire("other");
            Task<int> sweep = Sweep();
            start.SetResult();
            var results = await Task.WhenAll(old, other).WaitAsync(Ct);
            Assert.InRange(await sweep.WaitAsync(Ct), 0, 1);
            Assert.Single(results, x => x.IsAllowed);
            AssertSaturated(Assert.Single(results, x => !x.IsAllowed));
            Assert.Equal(1, queue.RetainedEntryCount);
            Assert.Equal(0, queue.PruneIdle());
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded,
                (await queue.TryAcquireAsync(results[0].IsAllowed ? "old" : "other", 1, Ct)).RejectionReason);

            async Task<RateLimitDecision> Acquire(string key) {
                await start.Task;
                return await queue.TryAcquireAsync(key, 1, Ct);
            }

            async Task<int> Sweep() {
                await start.Task;
                return queue.PruneIdle();
            }
        }
    }

    [Fact]
    public async Task TimerFailureDoesNotPinTheHolderAcrossReset() {
        HeldTimerClock clock = new() { RejectTimers = true };
        LeakyBucketQueueRateLimiter queue = new(3, TimeSpan.FromSeconds(3), 1, clock);
        Assert.True((await queue.TryAcquireAsync("original", 1, Ct)).IsAllowed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.TryAcquireAsync("original", 1, Ct).AsTask());

        queue.Reset();
        Assert.Equal(0, queue.RetainedEntryCount);
        Assert.True((await queue.TryAcquireAsync("new", 1, Ct)).IsAllowed);
    }

    [Fact]
    public async Task NamedPolicyCountsPrunedAndSaturatedWithoutIdentityTags() {
        const string policy = "bounded-leaky-queue-tracking-test";
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting().AddPolicy(policy, p => p.UseLeakyBucketQueue(1, Second, maxTrackedKeys: 1));
        using var provider = services.BuildServiceProvider();
        var queue = Assert.IsType<LeakyBucketQueueRateLimiter>(provider.GetRequiredService<IRateLimiter>().GetPolicy(policy));
        ConcurrentQueue<(string? Outcome, long Count, string[] Tags)> events = new();
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting" && instrument.Name == "rate_limit.partition.events") {
                source.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, count, tags, _) => {
            string? name = null, outcome = null;
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy") name = tag.Value as string;
                if(tag.Key == "rate_limit.outcome") outcome = tag.Value as string;
            }
            if(name == policy) {
                events.Enqueue((outcome, count, tags.ToArray().Select(x => x.Key).ToArray()));
            }
        });
        listener.Start();

        Assert.True((await queue.TryAcquireAsync("first-private-key", 1, Ct)).IsAllowed);
        AssertSaturated(await queue.TryAcquireAsync("second-private-key", 1, Ct));
        clock.Advance(Second);
        Assert.Equal(1, queue.PruneIdle());
        Assert.True((await queue.TryAcquireAsync("second-private-key", 1, Ct)).IsAllowed);

        Assert.Collection(events,
            saturated => { Assert.Equal("saturated", saturated.Outcome); Assert.Equal(1, saturated.Count); },
            pruned => { Assert.Equal("pruned", pruned.Outcome); Assert.Equal(1, pruned.Count); });
        Assert.All(events, measurement => Assert.Equal(new[] { "rate_limit.outcome", "rate_limit.policy" }, measurement.Tags.Order().ToArray()));
    }

    private static void AssertSaturated(RateLimitDecision decision) {
        Assert.False(decision.IsAllowed);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, decision.RejectionReason);
        Assert.Null(decision.RetryAfter);
        Assert.Null(decision.Remaining);
    }

    private sealed class HeldTimerClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private readonly ConcurrentQueue<(TimerCallback Callback, object? State)> _ready = new();
        private volatile bool _hold = true;

        public bool RejectTimers { get; init; }
        public override long TimestampFrequency => this._clock.TimestampFrequency;
        public override long GetTimestamp() => this._clock.GetTimestamp();
        public override DateTimeOffset GetUtcNow() => this._clock.GetUtcNow();
        public void Advance(TimeSpan amount) => this._clock.Advance(amount);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            if(this.RejectTimers) {
                throw new InvalidOperationException("Test timer registration failure.");
            }
            return this._clock.CreateTimer(s => {
                if(this._hold) {
                    this._ready.Enqueue((callback, s));
                }
                else {
                    callback(s);
                }
            }, state, dueTime, period);
        }

        public void ReleaseTimers() {
            this._hold = false;
            while(this._ready.TryDequeue(out var timer)) {
                timer.Callback(timer.State);
            }
        }
    }
}
