using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

public sealed class BoundedTokenBucketRateLimiterTests {
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(102);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void RetainedKeyLimitMustBePositive(int max) {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TokenBucketRateLimiter(7, Window, max));
    }

    [Fact]
    public async Task SaturatedPeekDoesNotOpenAColdBucketBeforeTheExactFullRefillDeadline() {
        FakeTimeProvider clock = new();
        TokenBucketRateLimiter limiter = new(7, Window, 1, clock);
        Assert.True((await limiter.TryAcquireAsync("spent", 7, Ct)).IsAllowed);
        clock.Advance(Window - TimeSpan.FromTicks(1));

        for(int i = 0; i < 64; i++)
            Assert.Equal(new RateLimitHeadroom(7, 0, TimeSpan.FromTicks(1)), await limiter.PeekAsync($"unknown-{i}", Ct));
        Assert.Equal(1, limiter.RetainedEntryCount);
        Assert.Equal(new RateLimitHeadroom(7, 6, TimeSpan.FromTicks(1)), await limiter.PeekAsync("spent", Ct));
        var oversized = await limiter.TryAcquireAsync("unknown", 8, Ct);
        Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, oversized.RejectionReason);
        var blocked = await limiter.TryAcquireAsync("unknown", 1, Ct);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, blocked.RejectionReason);
        Assert.Equal(TimeSpan.FromTicks(1), blocked.RetryAfter);
        Assert.Equal(0, limiter.PruneIdle());

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(new RateLimitHeadroom(7, 7, TimeSpan.Zero), await limiter.PeekAsync("unknown", Ct));
        Assert.Equal(new RateLimitHeadroom(7, 7, TimeSpan.Zero), await limiter.PeekAsync("spent", Ct));
        Assert.Equal(1, limiter.RetainedEntryCount); // Peek projected admission; did not prune.
        Assert.True((await limiter.TryAcquireAsync("unknown", 7, Ct)).IsAllowed);
        Assert.Equal(1, limiter.RetainedEntryCount);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached,
            (await limiter.TryAcquireAsync("spent", 1, Ct)).RejectionReason);
    }

    [Fact]
    public async Task KnownLiveKeysMatchTheLegacyRefillAndOwnerCanPruneOnlyAfterIdle() {
        FakeTimeProvider clock = new();
        TokenBucketRateLimiter bounded = new(7, Window, 1, clock), legacy = new(7, Window, clock);
        foreach(var bucket in new[] { bounded, legacy }) Assert.True((await bucket.TryAcquireAsync("known", 6, Ct)).IsAllowed);
        clock.Advance(TimeSpan.FromMilliseconds(30));

        Assert.Equal(0, bounded.PruneIdle());
        Assert.Equal(await legacy.PeekAsync("known", Ct), await bounded.PeekAsync("known", Ct));
        Assert.Equal(await legacy.TryAcquireAsync("known", 3, Ct), await bounded.TryAcquireAsync("known", 3, Ct));
        clock.Advance(Window - TimeSpan.FromTicks(1));
        Assert.Equal(0, bounded.PruneIdle());
        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(1, bounded.PruneIdle());
        Assert.Equal(0, bounded.RetainedEntryCount);
        Assert.Equal(0, legacy.PruneIdle());
        Assert.Equal(1, legacy.RetainedEntryCount);
        Assert.True((await bounded.TryAcquireAsync("another", 7, Ct)).IsAllowed);
        bounded.Reset();
        Assert.Equal(0, bounded.RetainedEntryCount);
        Assert.True((await bounded.TryAcquireAsync("known", 7, Ct)).IsAllowed);
    }

    [Fact]
    public async Task ExpiryAndTwoReacquisitionsUnderOneGateNeverOverbookOrDeleteAReplacement() {
        for(int round = 0; round < 64; round++) {
            GatedClock clock = new();
            TokenBucketRateLimiter limiter = new(7, Window, 1, clock);
            Assert.True((await limiter.TryAcquireAsync("old", 7, Ct)).IsAllowed);
            clock.Advance(Window);
            CancellationToken ct = Ct;
            // Do not block a pool worker at the deliberately held pruner gate.
            Task<int> prune = Task.Factory.StartNew(() => {
                clock.PauseNextSample();
                return limiter.PruneIdle();
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Task<RateLimitDecision>[] attempts;
            try {
                // The pruner holds the bounded gate after it samples time but before it removes the prior entry.
                await clock.Paused.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                TaskCompletionSource bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
                int started = 0;
                attempts = [Acquire("old"), Acquire("other")];
                await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Assert.All(attempts, attempt => Assert.False(attempt.IsCompleted));

                Task<RateLimitDecision> Acquire(string key) => Task.Factory.StartNew(() => {
                    if(Interlocked.Increment(ref started) == 2) bothStarted.TrySetResult();
                    return limiter.TryAcquireAsync(key, 7, ct).AsTask();
                }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            }
            finally {
                clock.Resume();
            }

            Assert.Equal(1, await prune.WaitAsync(TimeSpan.FromSeconds(10), Ct));
            var results = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Single(results, decision => decision.IsAllowed);
            Assert.Single(results, decision => decision.RejectionReason == RateLimitRejectionReason.PartitionLimitReached);
            Assert.Equal(1, limiter.RetainedEntryCount);
            Assert.Equal(0, limiter.PruneIdle());
            string winner = results[0].IsAllowed ? "old" : "other";
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await limiter.TryAcquireAsync(winner, 1, Ct)).RejectionReason);
        }
    }

    private sealed class GatedClock : TimeProvider {
        private readonly FakeTimeProvider _inner = new();
        private readonly AsyncLocal<bool> _pauseNext = new();
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Paused => this._paused.Task;
        public void PauseNextSample() => this._pauseNext.Value = true;
        public void Resume() => this._resume.TrySetResult();
        public void Advance(TimeSpan amount) => this._inner.Advance(amount);
        public override long TimestampFrequency => this._inner.TimestampFrequency;

        public override long GetTimestamp() {
            long value = this._inner.GetTimestamp();
            if(this._pauseNext.Value) {
                this._pauseNext.Value = false;
                this._paused.TrySetResult();
                this._resume.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            }
            return value;
        }
    }
}
