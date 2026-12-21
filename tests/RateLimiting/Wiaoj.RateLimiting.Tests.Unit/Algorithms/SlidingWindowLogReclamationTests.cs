using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "SlidingWindowLogReclamation")]
public sealed class SlidingWindowLogReclamationTests {
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Oversized_requests_create_no_logs_and_maintenance_preserves_active_weight() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        using SlidingWindowLogRateLimiter limiter = new(3, Window, clock);

        for(int index = 0; index < 160; index++) {
            Assert.True((await limiter.TryAcquireAsync($"idle-{index}", 1, ct)).IsAllowed);
            Assert.False((await limiter.TryAcquireAsync($"denied-{index}", 4, ct)).IsAllowed);
        }
        Assert.Equal(160, limiter.TrackedKeyCount);

        clock.Advance(TimeSpan.FromSeconds(9));
        Assert.True((await limiter.TryAcquireAsync("active", 3, ct)).IsAllowed);

        // Do not touch any quiet key or call Reset. Successive timer ticks complete a sweep.
        for(int second = 0; second < 8; second++) {
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        Assert.Equal(1, limiter.TrackedKeyCount);
        RateLimitDecision denied = await limiter.TryAcquireAsync("active", 1, ct);
        Assert.False(denied.IsAllowed);
        Assert.Equal(TimeSpan.FromSeconds(2), denied.RetryAfter);
        RateLimitDecision returning = await limiter.TryAcquireAsync("idle-0", 2, ct);
        Assert.True(returning.IsAllowed);
        Assert.Equal(1, returning.Remaining);
    }

    [Fact]
    public async Task Maintenance_does_not_expire_an_entry_at_exact_window_boundary() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        using SlidingWindowLogRateLimiter limiter = new(2, Window, clock);
        Assert.True((await limiter.TryAcquireAsync("key", 2, ct)).IsAllowed);

        clock.Advance(Window);
        Assert.Equal(1, limiter.TrackedKeyCount);
        RateLimitDecision boundary = await limiter.TryAcquireAsync("key", 1, ct);
        Assert.False(boundary.IsAllowed);
        Assert.Equal(TimeSpan.Zero, boundary.RetryAfter);

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.True((await limiter.TryAcquireAsync("key", 2, ct)).IsAllowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Retired_holder_cannot_admit_alongside_its_replacement(bool bounded) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int iteration = 0; iteration < 64; iteration++) {
            var clock = new GatedClock();
            using SlidingWindowLogRateLimiter limiter = bounded ? new(1, Window, 1, clock) : new(1, Window, clock);
            // The delayed request publishes a holder before sampling the clock.
            // Let maintenance retire it while a replacement fills quota.

            Task<RateLimitDecision> delayed = Task.Run(async () => {
                clock.PauseNextSample();
                return await limiter.TryAcquireAsync("race", 1, ct);
            }, ct);

            try {
                await clock.Paused.WaitAsync(ct);
                clock.Advance(TimeSpan.FromSeconds(3));
                Assert.Equal(0, limiter.TrackedKeyCount);
                Assert.True((await limiter.TryAcquireAsync("race", 1, ct)).IsAllowed);
                if(bounded) {
                    var saturated = await limiter.TryAcquireAsync("other", 1, ct);
                    Assert.Equal(RateLimitRejectionReason.PartitionLimitReached, saturated.RejectionReason);
                }
            } finally {
                clock.Resume();
            }

            RateLimitDecision afterRetire = await delayed.WaitAsync(ct);
            Assert.False(afterRetire.IsAllowed);
            Assert.Equal(Window, afterRetire.RetryAfter);
            Assert.Equal(1, limiter.TrackedKeyCount);
        }
    }

    [Fact]
    public async Task Composite_disposes_tier_maintenance() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        SlidingWindowLogRateLimiter limiter = new(1, Window, clock);
        CompositeRateLimiter composite = new(limiter);
        Assert.True((await composite.TryAcquireAsync("old", 1, ct)).IsAllowed);

        composite.Dispose();
        clock.Advance(Window + TimeSpan.FromSeconds(1));

        // The timer is stopped, so nothing reclaimed the idle log behind the limiter's back.
        Assert.Equal(1, limiter.TrackedKeyCount);
        limiter.Dispose(); // Idempotent with the composite-owned disposal above.
    }

    [Fact]
    public async Task Provider_disposes_a_resolved_maintenance_timer() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(counters => counters.UseInMemory());
        services.AddWiaojRateLimiting(rate => rate.AddPolicy("log", policy => policy.UseSlidingWindowLog(1, Window)));
        ServiceProvider provider = services.BuildServiceProvider();
        var limiter = Assert.IsType<SlidingWindowLogRateLimiter>(
            provider.GetRequiredService<IRateLimiter>().GetPolicy("log"));
        Assert.True((await limiter.TryAcquireAsync("old", 1, ct)).IsAllowed);

        provider.Dispose();
        clock.Advance(Window + TimeSpan.FromSeconds(3));

        Assert.Equal(1, limiter.TrackedKeyCount);
    }

    [Fact]
    public async Task Decorator_forwards_disposal_to_its_inner_algorithm() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        SlidingWindowLogRateLimiter inner = new(1, Window, clock);
        ResilientRateLimiter decorator = new(inner);
        Assert.True((await decorator.TryAcquireAsync("old", 1, ct)).IsAllowed);

        decorator.Dispose();
        clock.Advance(Window + TimeSpan.FromSeconds(3));

        Assert.Equal(1, inner.TrackedKeyCount);
    }

    [Fact]
    public void Double_dispose_of_composite_disposes_each_tier_once() {
        CountingTier tier = new();
        CompositeRateLimiter composite = new(tier);

        composite.Dispose();
        composite.Dispose();

        Assert.Equal(1, tier.DisposeCount);
    }

    [Fact]
    public async Task Concurrent_dispose_and_timer_tick_are_safe() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int round = 0; round < 50; round++) {
            FakeTimeProvider clock = new();
            SlidingWindowLogRateLimiter limiter = new(1, Window, clock);
            Assert.True((await limiter.TryAcquireAsync("old", 1, ct)).IsAllowed);

            Task tick = Task.Run(() => clock.Advance(Window + TimeSpan.FromSeconds(3)), ct);
            Task dispose = Task.Run(limiter.Dispose, ct);
            await Task.WhenAll(tick, dispose).WaitAsync(ct);
            limiter.Dispose();
        }
    }

    [Fact]
    public void Decorator_dispose_is_idempotent() {
        CountingTier inner = new();
        ResilientRateLimiter decorator = new(inner);

        decorator.Dispose();
        decorator.Dispose();

        Assert.Equal(1, inner.DisposeCount);
    }

    [Fact]
    public void GetPolicy_after_dispose_throws() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting();
        using ServiceProvider provider = services.BuildServiceProvider();
        var limiter = Assert.IsType<DefaultRateLimiter>(provider.GetRequiredService<IRateLimiter>());

        limiter.Dispose();

        Assert.Throws<ObjectDisposedException>(() => limiter.GetPolicy("missing"));
    }

    [Fact]
    public void Concurrent_default_limiter_dispose_is_safe() {
        for(int round = 0; round < 50; round++) {
            CountingTier tier = new();
            ServiceCollection services = new();
            services.AddWiaojRateLimiting().AddPolicy("spy", policy => policy.UseAlgorithm(_ => tier));
            using ServiceProvider provider = services.BuildServiceProvider();
            var limiter = Assert.IsType<DefaultRateLimiter>(provider.GetRequiredService<IRateLimiter>());
            Assert.Same(tier, limiter.GetPolicy("spy"));

            Parallel.For(0, 50, _ => limiter.Dispose());

            Assert.Equal(1, tier.DisposeCount);
        }
    }

    private sealed class CountingTier : IRateLimitAlgorithm, IDisposable {
        private int _disposeCount;
        public int DisposeCount => Volatile.Read(ref this._disposeCount);

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(RateLimitDecision.Allowed());

        public void Dispose() => Interlocked.Increment(ref this._disposeCount);
    }

    private sealed class GatedClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private readonly AsyncLocal<bool> _pauseNext = new();
        private readonly TaskCompletionSource _paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Paused => this._paused.Task;
        public void PauseNextSample() => this._pauseNext.Value = true;
        public void Resume() => this._resume.TrySetResult();
        public void Advance(TimeSpan amount) => this._clock.Advance(amount);
        public override long TimestampFrequency => this._clock.TimestampFrequency;

        public override long GetTimestamp() {
            long time = this._clock.GetTimestamp();
            if(this._pauseNext.Value) {
                this._pauseNext.Value = false;
                this._paused.TrySetResult();
                this._resume.Task.GetAwaiter().GetResult();
            }
            return time;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            this._clock.CreateTimer(callback, state, dueTime, period);
    }
}
