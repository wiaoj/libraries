using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

public sealed class SlidingWindowLogHeadroomTests {
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RepeatedReadsDoNotConsumeAndKeepTheInclusiveWeightedBoundary() {
        FakeTimeProvider clock = new();
        SlidingWindowLogRateLimiter limiter = new(5, Window, clock);
        Assert.True((await limiter.TryAcquireAsync("known", 2, Ct)).IsAllowed);
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.True((await limiter.TryAcquireAsync("known", 1, Ct)).IsAllowed);
        clock.Advance(TimeSpan.FromSeconds(6));
        for(int i = 0; i < 64; i++)
            Assert.Equal(new RateLimitHeadroom(5, 2, TimeSpan.FromSeconds(1) + Tick), await limiter.PeekAsync("known", Ct));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(new RateLimitHeadroom(5, 2, Tick), await limiter.PeekAsync("known", Ct));
        Assert.False((await limiter.TryAcquireAsync("known", 3, Ct)).IsAllowed);
        clock.Advance(Tick);
        Assert.Equal(new RateLimitHeadroom(5, 4, TimeSpan.FromSeconds(3)), await limiter.PeekAsync("known", Ct));
        Assert.Equal(0, (await limiter.TryAcquireAsync("known", 4, Ct)).Remaining);
        Assert.False((await limiter.TryAcquireAsync("known", 1, Ct)).IsAllowed);
        Assert.Equal(1, limiter.TrackedKeyCount);
    }

    [Fact]
    public async Task ExpiredObservationsNeverPruneOrAllocateAndBoundedColdKeysNeverOverstateAdmission() {
        FakeTimeProvider clock = new();
        TimeSpan shortWindow = TimeSpan.FromMilliseconds(100);
        SlidingWindowLogRateLimiter limiter = new(3, shortWindow, 1, clock);
        for(int i = 0; i < 2048; i++)
            Assert.Equal(new RateLimitHeadroom(3, 3, TimeSpan.Zero), await limiter.PeekAsync($"cold-{i}", Ct));
        Assert.Equal(0, limiter.TrackedKeyCount);

        Assert.True((await limiter.TryAcquireAsync("known", 3, Ct)).IsAllowed);
        clock.Advance(shortWindow + Tick); // Below the one-second minimum sweep interval.
        for(int i = 0; i < 64; i++) {
            Assert.Equal(new RateLimitHeadroom(3, 3, TimeSpan.Zero), await limiter.PeekAsync("known", Ct));
            Assert.Equal(new RateLimitHeadroom(3, 0, TimeSpan.Zero), await limiter.PeekAsync($"new-{i}", Ct));
        }
        Assert.Equal(1, limiter.TrackedKeyCount);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached,
            (await limiter.TryAcquireAsync("new", 1, Ct)).RejectionReason);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, limiter.TrackedKeyCount);
        Assert.Equal(new RateLimitHeadroom(3, 3, TimeSpan.Zero), await limiter.PeekAsync("new", Ct));
        Assert.Equal(0, limiter.TrackedKeyCount);
    }

    [Fact]
    public async Task NamedHeadroomEmitsNoDecisionsOrCostAndHonorsCancellation() {
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(rate => rate.AddPolicy("headroom-log", p => p.UseSlidingWindowLog(3, Window)));
        using var provider = services.BuildServiceProvider();
        var algorithm = provider.GetRequiredService<IRateLimiter>().GetPolicy("headroom-log");
        var headroom = Assert.IsAssignableFrom<IRateLimitHeadroom>(algorithm);
        Assert.True((await algorithm.TryAcquireAsync("known", 2, Ct)).IsAllowed);
        using MeterListener listener = new();
        AsyncLocal<bool> peeking = new();
        int decisions = 0;
        listener.InstrumentPublished = (instrument, owner) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting"
                && instrument.Name is "rate_limit.decisions" or "rate_limit.cost.consumed")
                owner.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => {
            if(peeking.Value) decisions++;
        });
        listener.Start();

        peeking.Value = true;
        try {
            Assert.Equal(1, (await headroom.PeekAsync("known", Ct)).Remaining);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                headroom.PeekAsync("cold", new CancellationToken(canceled: true)).AsTask());
        }
        finally {
            peeking.Value = false;
        }
        Assert.Equal(0, decisions);
        Assert.True((await algorithm.TryAcquireAsync("known", 1, Ct)).IsAllowed);
        Assert.False((await algorithm.TryAcquireAsync("known", 1, Ct)).IsAllowed);
    }

    [Fact]
    public async Task PeekRacesWithRetirementAndReadsTheReplacementHolderWithoutChangingIt() {
        for(int round = 0; round < 64; round++) {
            GatedClock clock = new();
            SlidingWindowLogRateLimiter limiter = new(3, Window, 1, clock);
            Assert.True((await limiter.TryAcquireAsync("known", 1, Ct)).IsAllowed);
            Task<RateLimitHeadroom> peek = Task.Run(async () => {
                clock.PauseNextSample();
                return await limiter.PeekAsync("known", Ct);
            }, Ct);
            try {
                await clock.Paused.WaitAsync(TimeSpan.FromSeconds(5), Ct);
                clock.Advance(Window + TimeSpan.FromSeconds(3));
                Assert.Equal(0, limiter.TrackedKeyCount);
                Assert.True((await limiter.TryAcquireAsync("known", 2, Ct)).IsAllowed);
            }
            finally {
                clock.Resume();
            }
            Assert.Equal(new RateLimitHeadroom(3, 1, Window + Tick),
                await peek.WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.Equal(0, (await limiter.TryAcquireAsync("known", 1, Ct)).Remaining);
            Assert.Equal(1, limiter.TrackedKeyCount);
        }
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
                this._resume.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            }
            return time;
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            this._clock.CreateTimer(callback, state, dueTime, period);
    }
}
