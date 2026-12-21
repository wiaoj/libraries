using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

/// <summary>
/// Headroom behavior for every supported algorithm, the capability matrix documented in the
/// RateLimiting README, and the per-algorithm boundaries that are not shared.
/// </summary>
[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "Headroom")]
public sealed class HeadroomTests {
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum HeadroomKind {
        TokenBucket,
        SlidingWindow,
        SlidingWindowLog,
        Gcra
    }

    private static HeadroomCase Create(HeadroomKind kind, int limit = 10, TimeSpan? window = null) {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        DistributedCounterTestContext counters = new(clock);
        TimeSpan duration = window ?? Window;
        IRateLimitAlgorithm algorithm = kind switch {
            HeadroomKind.TokenBucket => new TokenBucketRateLimiter(limit, duration, clock),
            HeadroomKind.SlidingWindow => new SlidingWindowRateLimiter(counters.Factory, "headroom", limit, duration, clock),
            HeadroomKind.SlidingWindowLog => new SlidingWindowLogRateLimiter(limit, duration, clock),
            HeadroomKind.Gcra => new GcraRateLimiter(counters.Factory, "headroom", limit, duration, clock),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return new(algorithm, clock);
    }

    private sealed class HeadroomCase(IRateLimitAlgorithm algorithm, FakeTimeProvider clock) : IDisposable {
        public IRateLimitAlgorithm Algorithm { get; } = algorithm;
        public IRateLimitHeadroom Headroom { get; } = (IRateLimitHeadroom)algorithm;
        public FakeTimeProvider Clock { get; } = clock;

        public void Dispose() {
            if(this.Algorithm is IDisposable disposable) disposable.Dispose();
        }
    }

    [Trait("Category", "Unit")]
    [Trait("Component", "RateLimiting")]
    [Trait("Feature", "Headroom")]
    public sealed class TheSharedPeekContract {

        [Theory]
        [InlineData(HeadroomKind.TokenBucket)]
        [InlineData(HeadroomKind.SlidingWindow)]
        [InlineData(HeadroomKind.SlidingWindowLog)]
        [InlineData(HeadroomKind.Gcra)]
        public async Task Peeking_spends_nothing_however_often(HeadroomKind kind) {
            using HeadroomCase quota = Create(kind, limit: 3);

            await quota.Algorithm.TryAcquireAsync("k", 2, Ct);
            for(int i = 0; i < 5; i++) {
                Assert.Equal(1, (await quota.Headroom.PeekAsync("k", Ct)).Remaining);
            }

            RateLimitDecision last = await quota.Algorithm.TryAcquireAsync("k", 1, Ct);
            Assert.True(last.IsAllowed);
            Assert.Equal(0, last.Remaining);
        }

        [Theory]
        [InlineData(HeadroomKind.TokenBucket)]
        [InlineData(HeadroomKind.SlidingWindow)]
        [InlineData(HeadroomKind.SlidingWindowLog)]
        [InlineData(HeadroomKind.Gcra)]
        public async Task An_exhausted_key_reads_zero_never_below(HeadroomKind kind) {
            using HeadroomCase quota = Create(kind, limit: 2);

            await quota.Algorithm.TryAcquireAsync("x", 2, Ct);

            Assert.False((await quota.Algorithm.TryAcquireAsync("x", 1, Ct)).IsAllowed);
            Assert.Equal(0, (await quota.Headroom.PeekAsync("x", Ct)).Remaining);
        }

        [Theory]
        [InlineData(HeadroomKind.TokenBucket, null)]
        [InlineData(HeadroomKind.TokenBucket, "")]
        [InlineData(HeadroomKind.SlidingWindow, null)]
        [InlineData(HeadroomKind.SlidingWindow, "")]
        [InlineData(HeadroomKind.SlidingWindowLog, null)]
        [InlineData(HeadroomKind.SlidingWindowLog, "")]
        [InlineData(HeadroomKind.Gcra, null)]
        [InlineData(HeadroomKind.Gcra, "")]
        public async Task Null_or_empty_key_is_rejected(HeadroomKind kind, string? key) {
            using HeadroomCase quota = Create(kind);

            await Assert.ThrowsAnyAsync<ArgumentException>(() => quota.Headroom.PeekAsync(key!, Ct).AsTask());
        }
    }

    [Trait("Category", "Unit")]
    [Trait("Component", "RateLimiting")]
    [Trait("Feature", "Headroom")]
    public sealed class TheCapabilityMatrix {
        private sealed record Request(string Tenant);

        [Fact]
        public void SupportedAlgorithms_ExposeHeadroom() {
            FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            DistributedCounterTestContext counters = new(clock);
            SlidingWindowLogRateLimiter log = new(4, Window, clock);

            Assert.IsAssignableFrom<IRateLimitHeadroom>(new TokenBucketRateLimiter(4, Window, clock));
            Assert.IsAssignableFrom<IRateLimitHeadroom>(
                new SlidingWindowRateLimiter(counters.Factory, "capability", 4, Window, clock));
            Assert.IsAssignableFrom<IRateLimitHeadroom>(log);
            Assert.IsAssignableFrom<IRateLimitHeadroom>(
                new GcraRateLimiter(counters.Factory, "capability", 4, Window, clock));
        }

        [Fact]
        public void UnsupportedAlgorithms_AreDeliberatelyMarked() {
            FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            DistributedCounterTestContext counters = new(clock);
            SlidingWindowLogRateLimiter log = new(4, Window, clock);
            CompositeRateLimiter composite = new(new TokenBucketRateLimiter(4, Window, clock), log);

            Assert.IsNotAssignableFrom<IRateLimitHeadroom>(new FixedWindowRateLimiter(counters.Factory, 4, Window));
            Assert.IsNotAssignableFrom<IRateLimitHeadroom>(new LeakyBucketQueueRateLimiter(4, Window, clock));
            Assert.IsNotAssignableFrom<IRateLimitHeadroom>(composite);
        }

        [Fact]
        public void NegativeCacheDecorator_DoesNotClaimHeadroomItCannotServe() {
            FakeTimeProvider clock = new();
            TokenBucketRateLimiter inner = new(4, Window, clock);
            NegativeCacheRateLimiter cache = new(inner, clock);

            Assert.IsAssignableFrom<IRateLimitHeadroom>(inner);
            Assert.IsNotAssignableFrom<IRateLimitHeadroom>(cache);
        }

        [Fact]
        public void TypedPolicyTrees_DoNotExposeHeadroom() {
            ServiceCollection services = new();
            services.AddSingleton<TimeProvider>(new FakeTimeProvider());
            services.AddWiaojRateLimiting().AddPartitionedPolicy<Request>(root => root.UseTokenBucket(4, Window));
            using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

            var limiter = provider.GetRequiredService<IPartitionedRateLimiter<Request>>();

            Assert.IsNotAssignableFrom<IRateLimitHeadroom>(limiter);
        }
    }

    [Trait("Category", "Unit")]
    [Trait("Component", "RateLimiting")]
    [Trait("Feature", "Headroom")]
    public sealed class TheTokenBucket {
        [Fact]
        public async Task NamedTokenBucketReportsRefillWithoutSpendingOrPublishingDecisions() {
            FakeTimeProvider clock = new();
            ServiceCollection services = new();
            services.AddSingleton<TimeProvider>(clock);
            services.AddWiaojRateLimiting(rate => rate.AddPolicy("local", p => p.UseTokenBucket(8, TimeSpan.FromSeconds(8))));
            using var provider = services.BuildServiceProvider();
            var quota = provider.GetRequiredService<IRateLimiter>().GetPolicy("local");
            IRateLimitHeadroom headroom = Assert.IsAssignableFrom<IRateLimitHeadroom>(quota);
            Assert.True((await quota.TryAcquireAsync("live", 6, Ct)).IsAllowed);
            clock.Advance(TimeSpan.FromSeconds(2));

            AsyncLocal<bool> peeking = new();
            int events = 0;
            using MeterListener listener = new() {
                InstrumentPublished = (instrument, source) => {
                    if(instrument.Meter.Name == "Wiaoj.RateLimiting"
                        && instrument.Name is "rate_limit.decisions" or "rate_limit.cost.consumed")
                        source.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, _, _, _) => {
                if(peeking.Value) events++;
            });
            listener.Start();

            peeking.Value = true;
            try {
                for(int i = 0; i < 100; i++)
                    Assert.Equal(new RateLimitHeadroom(8, 4, TimeSpan.FromSeconds(4)), await headroom.PeekAsync("live", Ct));
            }
            finally {
                peeking.Value = false;
            }
            Assert.Equal(0, events);
            Assert.True((await quota.TryAcquireAsync("live", 4, Ct)).IsAllowed);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, (await quota.TryAcquireAsync("live", 1, Ct)).RejectionReason);
        }

        [Fact]
        public async Task ColdPeeksDoNotCreateKeysAndKnownBucketsStayFullAfterIdleReads() {
            FakeTimeProvider clock = new();
            TokenBucketRateLimiter quota = new(2, TimeSpan.FromSeconds(10), clock);
            string[] keys = Enumerable.Range(0, 2048).Select(i => $"cold-{i}").ToArray();
            Assert.True((await quota.TryAcquireAsync("touched", 2, Ct)).IsAllowed);
            foreach(string key in keys)
                Assert.Equal(new RateLimitHeadroom(2, 2, TimeSpan.Zero), await quota.PeekAsync(key, Ct));
            Assert.Equal(new RateLimitHeadroom(2, 0, TimeSpan.FromSeconds(10)), await quota.PeekAsync("touched", Ct));
            clock.Advance(TimeSpan.FromSeconds(15));
            Assert.Equal(new RateLimitHeadroom(2, 2, TimeSpan.Zero), await quota.PeekAsync("touched", Ct));
            Assert.True((await quota.TryAcquireAsync("touched", 2, Ct)).IsAllowed);
        }

        [Theory]
        [InlineData(-1, 6, 1, false)]
        [InlineData(0, 7, 0, true)]
        [InlineData(1, 7, 0, true)]
        public async Task EmptyBucketRefillsExactlyAtTheConfiguredTick(int offset, int remaining, int resetTicks, bool allowed) {
            FakeTimeProvider clock = new();
            TimeSpan window = TimeSpan.FromMilliseconds(102);
            TokenBucketRateLimiter quota = new(7, window, clock);
            Assert.True((await quota.TryAcquireAsync("client", 7, Ct)).IsAllowed);
            clock.Advance(window + TimeSpan.FromTicks(offset));

            Assert.Equal(new RateLimitHeadroom(7, remaining, TimeSpan.FromTicks(resetTicks)), await quota.PeekAsync("client", Ct));
            var decision = await quota.TryAcquireAsync("client", 7, Ct);
            Assert.Equal(allowed, decision.IsAllowed);
            if(!allowed) Assert.Equal(TimeSpan.FromTicks(1), decision.RetryAfter);
        }

        [Fact]
        public async Task LongWindowCannotRoundUpToFullOneTickEarly() {
            FakeTimeProvider clock = new();
            // The last two tick counts are indistinguishable as doubles.
            TimeSpan window = TimeSpan.FromTicks(10_000_000_000_000_000L);
            TokenBucketRateLimiter quota = new(7, window, clock);
            Assert.True((await quota.TryAcquireAsync("client", 7, Ct)).IsAllowed);
            clock.Advance(window - TimeSpan.FromTicks(1));
            Assert.Equal(new RateLimitHeadroom(7, 6, TimeSpan.FromTicks(1)), await quota.PeekAsync("client", Ct));
            var denied = await quota.TryAcquireAsync("client", 7, Ct);
            Assert.False(denied.IsAllowed);
            Assert.Equal(TimeSpan.FromTicks(1), denied.RetryAfter);
            clock.Advance(TimeSpan.FromTicks(1));
            Assert.True((await quota.TryAcquireAsync("client", 7, Ct)).IsAllowed);
        }

        [Fact]
        public async Task MaxWindowAndCallerCancellationKeepTheirExactBoundary() {
            TokenBucketRateLimiter quota = new(1, TimeSpan.MaxValue, new FakeTimeProvider());
            Assert.True((await quota.TryAcquireAsync("client", 1, Ct)).IsAllowed);
            Assert.Equal(new RateLimitHeadroom(1, 0, TimeSpan.MaxValue), await quota.PeekAsync("client", Ct));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                quota.PeekAsync("cold", new CancellationToken(canceled: true)).AsTask());
        }
    }

    [Trait("Category", "Unit")]
    [Trait("Component", "RateLimiting")]
    [Trait("Feature", "Headroom")]
    public sealed class TheSlidingWindow {
        [Fact]
        public async Task AKeyNobodySpent_HasTheWholeLimit_UntilTheWindowCloses() {
            using HeadroomCase quota = Create(HeadroomKind.SlidingWindow);
            quota.Clock.Advance(TimeSpan.FromSeconds(5));

            RateLimitHeadroom headroom = await quota.Headroom.PeekAsync("fresh", Ct);

            Assert.Equal(new RateLimitHeadroom(10, 10, TimeSpan.FromSeconds(5)), headroom);
        }

        [Theory]
        [InlineData(60, 75, 3, 45)]
        [InlineData(10, 15, 5, 5)]
        public async Task ItReadsTheSameWeightedEstimate_AnAcquireIsRefusedBy(
            int windowSeconds, int advanceSeconds, int remaining, int resetSeconds) {
            using HeadroomCase quota = Create(HeadroomKind.SlidingWindow, window: TimeSpan.FromSeconds(windowSeconds));

            await quota.Algorithm.TryAcquireAsync("w", 8, Ct);
            quota.Clock.Advance(TimeSpan.FromSeconds(advanceSeconds));
            await quota.Algorithm.TryAcquireAsync("w", 1, Ct);

            RateLimitHeadroom headroom = await quota.Headroom.PeekAsync("w", Ct);

            Assert.Equal(remaining, headroom.Remaining);
            Assert.Equal(TimeSpan.FromSeconds(resetSeconds), headroom.ResetAfter);
            Assert.Equal(headroom.Remaining, (await quota.Algorithm.TryAcquireAsync("w", 1, Ct)).Remaining + 1);
        }
    }

    [Trait("Category", "Unit")]
    [Trait("Component", "RateLimiting")]
    [Trait("Feature", "Headroom")]
    public sealed class TheSlidingWindowLog {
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
                    await clock.Paused.WaitAsync(Ct);
                    clock.Advance(Window + TimeSpan.FromSeconds(3));
                    Assert.Equal(0, limiter.TrackedKeyCount);
                    Assert.True((await limiter.TryAcquireAsync("known", 2, Ct)).IsAllowed);
                }
                finally {
                    clock.Resume();
                }
                Assert.Equal(new RateLimitHeadroom(3, 1, Window + Tick), await peek.WaitAsync(Ct));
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
                    // GetTimestamp is synchronous: wait for the test to resume without a wall-clock deadline.
                    this._resume.Task.GetAwaiter().GetResult();
                }
                return time;
            }

            public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
                this._clock.CreateTimer(callback, state, dueTime, period);
        }
    }

    [Trait("Category", "Unit")]
    [Trait("Component", "RateLimiting")]
    [Trait("Feature", "Headroom")]
    public sealed class TheGcra {
        [Fact]
        public async Task AFreshKey_HasTheWholeLimit() {
            using HeadroomCase quota = Create(HeadroomKind.Gcra);

            RateLimitHeadroom headroom = await quota.Headroom.PeekAsync("fresh", Ct);

            Assert.Equal(new RateLimitHeadroom(10, 10, TimeSpan.Zero), headroom);
        }

        [Fact]
        public async Task RemainingAndResetAfterFollowTheStoredTat() {
            using HeadroomCase quota = Create(HeadroomKind.Gcra, limit: 4);
            // 10s period over 4 permits -> 2.5s emission interval; one unit pushes the TAT 2.5s ahead.
            await quota.Algorithm.TryAcquireAsync("k", 1, Ct);

            RateLimitHeadroom headroom = await quota.Headroom.PeekAsync("k", Ct);

            Assert.Equal(3, headroom.Remaining);
            Assert.Equal(TimeSpan.FromSeconds(2.5), headroom.ResetAfter);

            quota.Clock.Advance(TimeSpan.FromSeconds(2.5));
            RateLimitHeadroom later = await quota.Headroom.PeekAsync("k", Ct);
            Assert.Equal(4, later.Remaining);
            Assert.Equal(TimeSpan.Zero, later.ResetAfter);
        }
    }
}
