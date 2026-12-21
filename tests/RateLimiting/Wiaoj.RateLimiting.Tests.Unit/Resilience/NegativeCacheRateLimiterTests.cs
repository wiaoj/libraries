using System.Diagnostics.Metrics;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Extensions.Logging.Abstractions;

namespace Wiaoj.RateLimiting.Tests.Unit.Resilience;

[Trait("Category", "Unit")]
[Trait("Component", "Resilience")]
[Trait("Feature", "NegativeCache")]
public sealed class NegativeCacheRateLimiterTests {

    public sealed class TheConstructorValidation {

        [Fact]
        public void GivenNullInnerAlgorithm_ThrowsArgumentNullException() {
            Assert.ThrowsAny<ArgumentNullException>(() => new NegativeCacheRateLimiter(null!));
        }

        [Fact]
        public void GivenNullTimeProvider_ThrowsArgumentNullException() {
            MockRateLimitAlgorithm inner = new();
            Assert.ThrowsAny<ArgumentNullException>(() => new NegativeCacheRateLimiter(inner, null!));
        }
    }

    public sealed class TheNegativeCacheShortCircuiting {
        [Fact]
        public async Task MaximumTokenWindow_ReturnsDenialAndCountsDownWithoutOverflow() {
            FakeTimeProvider clock = new();
            var cache = new NegativeCacheRateLimiter(new TokenBucketRateLimiter(1, TimeSpan.MaxValue, clock), clock);
            var ct = TestContext.Current.CancellationToken;
            Assert.True((await cache.TryAcquireAsync("a", 1, ct)).IsAllowed);
            var denied = await cache.TryAcquireAsync("a", 1, ct);
            Assert.Equal(TimeSpan.MaxValue, denied.RetryAfter);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, denied.RejectionReason);
            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Equal(RateLimitDecision.Denied(denied.RejectionReason, TimeSpan.MaxValue - TimeSpan.FromSeconds(3), denied.Remaining),
                await cache.TryAcquireAsync("a", 1, ct));
        }

        [Fact]
        public async Task NearCalendarEnd_CacheExpiresAtExactElapsedDelay() {
            FakeTimeProvider clock = new(DateTimeOffset.MaxValue - TimeSpan.FromSeconds(10));
            MockRateLimitAlgorithm inner = new();
            var cache = new NegativeCacheRateLimiter(inner, clock);
            var ct = TestContext.Current.CancellationToken;
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.MaxValue));
            await cache.TryAcquireAsync("long", 1, ct);
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(5)));
            await cache.TryAcquireAsync("short", 1, ct);
            inner.SetOutcome(RateLimitDecision.Allowed());
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.True((await cache.TryAcquireAsync("short", 1, ct)).IsAllowed);
            Assert.False((await cache.TryAcquireAsync("long", 1, ct)).IsAllowed);
            Assert.Equal(3, inner.CallCount);
        }

        [Fact]
        public async Task CacheHit_PreservesReasonAndDoesNotApplyToAnotherCost() {
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            NegativeCacheRateLimiter cache = new(inner, clock);
            var ct = TestContext.Current.CancellationToken;
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(5), 1));
            await cache.TryAcquireAsync("a", 2, ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            inner.SetOutcome(RateLimitDecision.Allowed(0));
            var hit = await cache.TryAcquireAsync("a", 2, ct);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, hit.RejectionReason);
            Assert.Equal(TimeSpan.FromSeconds(4), hit.RetryAfter);
            Assert.Equal(1, hit.Remaining);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                cache.TryAcquireAsync("a", 2, new CancellationToken(true)).AsTask());
            Assert.True((await cache.TryAcquireAsync("a", 1, ct)).IsAllowed);
        }


        [Fact]
        public async Task WhenInnerDeniesWithRetryAfter_CachesDenialAndShortCircuitsSubsequentRequests() {
            // Arrange
            FakeTimeProvider timeProvider = new();
            MockRateLimitAlgorithm inner = new();
            NegativeCacheRateLimiter negativeCache = new(inner, timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "spammer_ip";

            // Configure inner to deny with 30s retry after
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(30), remaining: 0));

            // Act 1: First request hits inner algorithm
            RateLimitDecision d1 = await negativeCache.TryAcquireAsync(key, cost: 1, ct);

            // Assert 1
            Assert.False(d1.IsAllowed);
            Assert.Equal(1, inner.CallCount);

            // Act 2: Advance time 10 seconds into the 30s ban window
            timeProvider.Advance(TimeSpan.FromSeconds(10));

            // Second request must be short-circuited in RAM (Zero call to inner!)
            RateLimitDecision d2 = await negativeCache.TryAcquireAsync(key, cost: 1, ct);

            // Assert 2
            Assert.False(d2.IsAllowed);
            Assert.Equal(1, inner.CallCount); // Still 1! Inner algorithm was bypassed
            Assert.NotNull(d2.RetryAfter);
            Assert.Equal(20, (int)Math.Round(d2.RetryAfter.Value.TotalSeconds)); // 30s - 10s = 20s remaining

            // Act 3: Advance past the 30s ban window (21s more, total 31s)
            timeProvider.Advance(TimeSpan.FromSeconds(21));

            // Configure inner to allow on recovery
            inner.SetOutcome(RateLimitDecision.Allowed(remaining: 5));

            // Third request must now reach the inner algorithm again
            RateLimitDecision d3 = await negativeCache.TryAcquireAsync(key, cost: 1, ct);

            // Assert 3
            Assert.True(d3.IsAllowed);
            Assert.Equal(2, inner.CallCount); // Inner algorithm called again
        }

        [Fact]
        public async Task WhenInnerAllows_DoesNotCacheAndAlwaysPassesThrough() {
            // Arrange
            FakeTimeProvider timeProvider = new();
            MockRateLimitAlgorithm inner = new();
            NegativeCacheRateLimiter negativeCache = new(inner, timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "legit_user";

            inner.SetOutcome(RateLimitDecision.Allowed(remaining: 10));

            // Act: 5 consecutive allowed requests
            for(int i = 0; i < 5; i++) {
                RateLimitDecision decision = await negativeCache.TryAcquireAsync(key, cost: 1, ct);
                Assert.True(decision.IsAllowed);
            }

            // Assert: All 5 reached the inner algorithm (no caching of allowed requests)
            Assert.Equal(5, inner.CallCount);
        }
    }

    public sealed class TheStateReset {

        [Fact]
        public async Task Reset_ClearsAllCachedDenialsImmediately() {
            // Arrange
            FakeTimeProvider timeProvider = new();
            MockRateLimitAlgorithm inner = new();
            NegativeCacheRateLimiter negativeCache = new(inner, timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "cached_user";

            // Deny and cache for 10 minutes
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMinutes(10)));
            await negativeCache.TryAcquireAsync(key, cost: 1, ct);
            Assert.Equal(1, inner.CallCount);

            // Act: Reset cache
            negativeCache.Reset();

            // Next request should hit inner again instead of short-circuiting
            inner.SetOutcome(RateLimitDecision.Allowed(5));
            RateLimitDecision decision = await negativeCache.TryAcquireAsync(key, cost: 1, ct);

            // Assert
            Assert.True(decision.IsAllowed);
            Assert.Equal(2, inner.CallCount);
        }
    }

    public sealed class TheBoundedCache {
        private static CancellationToken Ct => TestContext.Current.CancellationToken;
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        [Fact]
        public async Task OldestDenialIsEvictedButItsAuthoritativeQuotaIsStillConsumed() {
            FakeTimeProvider clock = new();
            CountingAlgorithm inner = new(new TokenBucketRateLimiter(1, Window, clock));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, 2);

            foreach(string key in new[] { "a", "b", "c" }) {
                Assert.True((await cache.TryAcquireAsync(key, 1, Ct)).IsAllowed);
                Assert.False((await cache.TryAcquireAsync(key, 1, Ct)).IsAllowed);
            }
            Assert.Equal(2, cache.RetainedEntryCount);
            Assert.Equal(6, inner.Calls);
            Assert.False((await cache.TryAcquireAsync("b", 1, Ct)).IsAllowed);
            Assert.Equal(6, inner.Calls);
            Assert.False((await cache.TryAcquireAsync("a", 1, Ct)).IsAllowed);
            Assert.Equal(7, inner.Calls);
            Assert.Equal(2, cache.RetainedEntryCount);

            clock.Advance(Window);
            Assert.True((await cache.TryAcquireAsync("a", 1, Ct)).IsAllowed);
            Assert.Equal(8, inner.Calls);
        }

        [Fact]
        public async Task ConcurrentExpiryAndReacquisitionKeepsTheCacheBoundedWithoutRestoringQuota() {
            const int maxEntries = 8;
            FakeTimeProvider clock = new();
            CountingAlgorithm inner = new(new TokenBucketRateLimiter(1, Window, clock));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, maxEntries);
            string[] keys = Enumerable.Range(0, 16).Select(i => $"key-{i}").ToArray();

            for(int round = 0; round < 50; round++) {
                TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<RateLimitDecision[]>[] traffic = keys.Select(Compete).ToArray();
                start.SetResult(true);
                foreach(var results in await Task.WhenAll(traffic)) {
                    Assert.Single(results, r => r.IsAllowed);
                    Assert.All(results.Where(r => !r.IsAllowed),
                        decision => Assert.Equal(RateLimitRejectionReason.QuotaExceeded, decision.RejectionReason));
                }
                Assert.Equal(maxEntries, cache.RetainedEntryCount);
                clock.Advance(Window);

                async Task<RateLimitDecision[]> Compete(string key) {
                    await start.Task.WaitAsync(Ct);
                    return await Task.WhenAll(Attempt(), Attempt(), Attempt());

                    Task<RateLimitDecision> Attempt() =>
                        Task.Run(async () => await cache.TryAcquireAsync(key, 1, Ct), Ct);
                }
            }
        }

        [Fact]
        public async Task CleanupMetricsCountReclaimedEntriesWithoutTaggingTheKey() {
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, Window));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, 4);
            await cache.TryAcquireAsync("private-tenant-a", 1, Ct);
            await cache.TryAcquireAsync("private-tenant-b", 1, Ct);

            List<(long Count, int TagCount)> measurements = [];
            using MeterListener listener = new() {
                InstrumentPublished = (instrument, source) => {
                    if(instrument.Meter.Name == "Wiaoj.RateLimiting"
                        && instrument.Name == "rate_limit.negative_cache.cleanups")
                        source.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, count, tags, _) => measurements.Add((count, tags.Length)));
            listener.Start();

            clock.Advance(Window);
            Assert.Equal(2, cache.PruneIdle());
            Assert.Equal((2L, 0), Assert.Single(measurements));
        }

        [Fact]
        public async Task ConcurrentIdleSweepAndReacquisitionKeepTheCacheConsistent() {
            const int maxEntries = 16;
            FakeTimeProvider clock = new();
            CountingAlgorithm inner = new(new TokenBucketRateLimiter(1, Window, clock));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, maxEntries);
            string[] keys = Enumerable.Range(0, 32).Select(i => $"key-{i}").ToArray();

            for(int round = 0; round < 50; round++) {
                foreach(string key in keys) await cache.TryAcquireAsync(key, 1, Ct);
                // A second acquisition of the same key is a denial (or a cached one), so the
                // sweep equality below cannot be a vacuous 0 == 0.
                await cache.TryAcquireAsync(keys[0], 1, Ct);
                Assert.InRange(cache.RetainedEntryCount, 1, maxEntries);
                clock.Advance(Window);
                await Parallel.ForAsync(0, 64, Ct, async (i, ct) => {
                    if(i % 2 == 0) {
                        cache.PruneIdle();
                    }
                    else {
                        await cache.TryAcquireAsync(keys[i % keys.Length], 1, ct);
                    }
                });
                Assert.InRange(cache.RetainedEntryCount, 0, maxEntries);
                clock.Advance(Window);
                Assert.Equal(cache.RetainedEntryCount, cache.PruneIdle());
                Assert.Equal(0, cache.RetainedEntryCount);
            }
        }

        [Fact]
        public async Task CacheResetCannotBeUndoneByAnInFlightDenial() {
            FakeTimeProvider clock = new();
            var release = new TaskCompletionSource<RateLimitDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
            CountingAlgorithm inner = new(new AsyncAlgorithm(release));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, 1);

            var inflight = cache.TryAcquireAsync("old", 1, Ct).AsTask();
            Assert.Equal(1, inner.Calls);
            cache.Reset();
            release.SetResult(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, Window));
            Assert.False((await inflight).IsAllowed);
            Assert.Equal(0, cache.RetainedEntryCount);
            Assert.False((await cache.TryAcquireAsync("old", 1, Ct)).IsAllowed);
            Assert.Equal(2, inner.Calls);
        }

        [Fact]
        public async Task StoreUnavailabilityIsNeverCachedEvenIfTheProviderSuppliesRetryAdvice() {
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, 1);
            RateLimitDecision unavailable = RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable, Window);
            inner.SetOutcome(unavailable);
            Assert.Equal(unavailable, await cache.TryAcquireAsync("client", 1, Ct));
            Assert.Equal(0, cache.RetainedEntryCount);
            inner.SetOutcome(RateLimitDecision.Allowed());
            Assert.True((await cache.TryAcquireAsync("client", 1, Ct)).IsAllowed);
            Assert.Equal(2, inner.CallCount);
        }

        [Fact]
        public async Task EvictionMetricsCountEntriesWithoutTaggingTheKey() {
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, Window));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, 1);
            AsyncLocal<bool> inFixture = new();
            List<(long Count, int TagCount)> measurements = [];
            using MeterListener listener = new() {
                InstrumentPublished = (instrument, source) => {
                    if(instrument.Meter.Name == "Wiaoj.RateLimiting"
                        && instrument.Name == "rate_limit.negative_cache.evictions")
                        source.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, count, tags, _) => {
                if(inFixture.Value) measurements.Add((count, tags.Length));
            });
            listener.Start();

            inFixture.Value = true;
            try {
                await cache.TryAcquireAsync("private-tenant-a", 1, Ct);
                await cache.TryAcquireAsync("private-tenant-b", 1, Ct);
            }
            finally {
                inFixture.Value = false;
            }

            Assert.Equal((1L, 0), Assert.Single(measurements));
        }

        [Fact]
        public async Task TheSweepCursorResumesPastLiveEntriesToReachExpiredOnes() {
            const int batch = NegativeCacheRateLimiter.MaxPruneExaminations;
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMinutes(10)));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance,
                (batch * 2) + 1);

            for(int i = 0; i < batch; i++) {
                await cache.TryAcquireAsync($"live-{i}", 1, Ct);
            }
            clock.Advance(TimeSpan.FromMinutes(9));
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(1)));
            for(int i = 0; i < batch; i++) {
                await cache.TryAcquireAsync($"short-{i}", 1, Ct);
            }
            clock.Advance(TimeSpan.FromSeconds(2));

            // The first pass examines only live entries; the cursor must resume at the second batch.
            Assert.Equal(0, cache.PruneIdle());
            Assert.Equal(batch, cache.PruneIdle());
            Assert.Equal(batch, cache.RetainedEntryCount);
        }

        [Fact]
        public void CapacityMustBePositive() =>
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new NegativeCacheRateLimiter(new MockRateLimitAlgorithm(),
                TimeProvider.System, NullLogger<NegativeCacheRateLimiter>.Instance, 0));

        [Fact]
        public async Task IdleSweepReclaimsExpiredDenialsInBoundedBatches() {
            const int extra = 8;
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(5)));
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance,
                NegativeCacheRateLimiter.MaxPruneExaminations + extra);
            for(int i = 0; i < NegativeCacheRateLimiter.MaxPruneExaminations + extra; i++) {
                Assert.False((await cache.TryAcquireAsync($"key-{i}", 1, Ct)).IsAllowed);
            }
            Assert.Equal(NegativeCacheRateLimiter.MaxPruneExaminations + extra, cache.RetainedEntryCount);

            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(NegativeCacheRateLimiter.MaxPruneExaminations, cache.PruneIdle());
            Assert.Equal(extra, cache.PruneIdle());
            Assert.Equal(0, cache.PruneIdle());
            Assert.Equal(0, cache.RetainedEntryCount);
        }

        [Fact]
        public async Task CapacityReclaimsExpiredEntriesBeforeDisplacingTheOldestLiveDenial() {
            FakeTimeProvider clock = new();
            MockRateLimitAlgorithm inner = new();
            NegativeCacheRateLimiter cache = new(inner, clock, NullLogger<NegativeCacheRateLimiter>.Instance, 2);

            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMinutes(10)));
            Assert.False((await cache.TryAcquireAsync("long", 1, Ct)).IsAllowed);
            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(1)));
            Assert.False((await cache.TryAcquireAsync("short", 1, Ct)).IsAllowed);
            clock.Advance(TimeSpan.FromSeconds(2));

            inner.SetOutcome(RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromMinutes(10)));
            Assert.False((await cache.TryAcquireAsync("new", 1, Ct)).IsAllowed);
            int calls = inner.CallCount;

            inner.SetOutcome(RateLimitDecision.Allowed());
            Assert.False((await cache.TryAcquireAsync("long", 1, Ct)).IsAllowed);
            Assert.Equal(calls, inner.CallCount);
            Assert.True((await cache.TryAcquireAsync("short", 1, Ct)).IsAllowed);
            Assert.Equal(calls + 1, inner.CallCount);
        }

        private sealed class CountingAlgorithm(IRateLimitAlgorithm inner) : IRateLimitAlgorithm {
            private int _calls;
            internal int Calls => Volatile.Read(ref this._calls);
            public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
                Interlocked.Increment(ref this._calls);
                return inner.TryAcquireAsync(key, cost, cancellationToken);
            }
        }

        private sealed class AsyncAlgorithm(TaskCompletionSource<RateLimitDecision> release) : IRateLimitAlgorithm {
            public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
                new(release.Task.WaitAsync(cancellationToken));
        }
    }

    private sealed class MockRateLimitAlgorithm : IRateLimitAlgorithm {
        private RateLimitDecision _outcome = RateLimitDecision.Allowed();
        private int _callCount;

        public int CallCount => Volatile.Read(ref this._callCount);

        public void SetOutcome(RateLimitDecision outcome) {
            this._outcome = outcome;
        }

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._callCount);
            return ValueTask.FromResult(this._outcome);
        }
    }
}