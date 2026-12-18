using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.Testing;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "SlidingWindow")]
public sealed class SlidingWindowRateLimiterTests {

    public sealed class TheConstructorValidation {

        [Fact]
        public void GivenNullFactory_ThrowsArgumentNullException() {
            Assert.ThrowsAny<ArgumentNullException>(() => new SlidingWindowRateLimiter(null!, "policy", 10, TimeSpan.FromMinutes(1)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        public void GivenNullOrWhitespacePolicyName_ThrowsArgumentException(string? invalidPolicy) {
            DistributedCounterTestContext context = new();
            Assert.ThrowsAny<ArgumentException>(() => new SlidingWindowRateLimiter(context.Factory, invalidPolicy!, 10, TimeSpan.FromMinutes(1)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void GivenZeroOrNegativeLimit_ThrowsArgumentOutOfRangeException(int invalidLimit) {
            DistributedCounterTestContext context = new();
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new SlidingWindowRateLimiter(context.Factory, "policy", invalidLimit, TimeSpan.FromMinutes(1)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void GivenZeroOrNegativeWindow_ThrowsArgumentOutOfRangeException(long invalidTicks) {
            DistributedCounterTestContext context = new();
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new SlidingWindowRateLimiter(context.Factory, "policy", 10, TimeSpan.FromTicks(invalidTicks)));
        }
    }

    public sealed class TheTryAcquireArgumentValidation {

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task GivenNullOrEmptyKey_ThrowsArgumentException(string? invalidKey) {
            DistributedCounterTestContext context = new();
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 10, window: TimeSpan.FromMinutes(1));

            await Assert.ThrowsAnyAsync<ArgumentException>(
                () => limiter.TryAcquireAsync(invalidKey!, cost: 1, TestContext.Current.CancellationToken).AsTask());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task GivenZeroOrNegativeCost_ThrowsArgumentOutOfRangeException(int invalidCost) {
            DistributedCounterTestContext context = new();
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 10, window: TimeSpan.FromMinutes(1));

            await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(
                () => limiter.TryAcquireAsync("client_1", invalidCost, TestContext.Current.CancellationToken).AsTask());
        }
    }

    public sealed class TheSlidingWindowMathAndWeighting {

        [Fact]
        public async Task InFreshWindow_WithNoPreviousWindow_AllowsUpToFullLimit() {
            // Arrange: 10 requests per 60-second window
            FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            DistributedCounterTestContext context = new(timeProvider);
            TimeSpan window = TimeSpan.FromSeconds(60);
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 10, window: window, timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_1";

            // Act: 6 requests in fresh window (Previous window is 0)
            RateLimitDecision d1 = await limiter.TryAcquireAsync(key, cost: 6, ct);

            // Assert
            Assert.True(d1.IsAllowed);
            Assert.Equal(4, d1.Remaining); // 10 - 6 = 4
        }

        [Fact]
        public async Task InSubsequentWindow_BlendsPreviousWindowCountBasedOnElapsedTimeWeight() {
            // Arrange: 10 requests per 60-second window
            DateTimeOffset startTime = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            FakeTimeProvider timeProvider = new(startTime);
            DistributedCounterTestContext context = new(timeProvider);
            TimeSpan window = TimeSpan.FromSeconds(60);
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 10, window: window, timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_weighted";

            // 1. Window 0 (12:00:00): Consume 8 units
            RateLimitDecision w0 = await limiter.TryAcquireAsync(key, cost: 8, ct);
            Assert.True(w0.IsAllowed);

            // 2. Advance time 30 seconds into Window 1 (12:01:30)
            // Elapsed in Window 1 = 30s. Previous window weight = 1.0 - (30/60) = 0.5
            // Previous window contributes: 8 * 0.5 = 4 units
            timeProvider.Advance(TimeSpan.FromSeconds(90)); // 60s + 30s

            // Act: Request 4 units in Window 1
            // Estimated total = (8 * 0.5) + 4 = 8 <= 10 -> Allowed!
            RateLimitDecision w1 = await limiter.TryAcquireAsync(key, cost: 4, ct);

            // Assert
            Assert.True(w1.IsAllowed);
            Assert.Equal(2, w1.Remaining); // 10 - 8 = 2 remaining
        }

        [Fact]
        public async Task RequestWithCostGreaterThanLimit_IsDeniedImmediatelyWithoutAlteringState() {
            // Arrange: Max limit is 5
            DistributedCounterTestContext context = new();
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 5, window: TimeSpan.FromMinutes(1));
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_overflow";

            // Act: Request 10 units (exceeds limit 5)
            RateLimitDecision decision = await limiter.TryAcquireAsync(key, cost: 10, ct);

            // Assert
            Assert.Null(decision.RetryAfter);
            Assert.False(decision.IsAllowed);
            Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, decision.RejectionReason);
            Assert.Null(decision.Remaining);
        }

        [Fact]
        public async Task AfterTwoFullWindowsElapsed_PreviousWindowWeightBecomesZeroAndAllowsFullLimit() {
            // Arrange
            DateTimeOffset startTime = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            FakeTimeProvider timeProvider = new(startTime);
            DistributedCounterTestContext context = new(timeProvider);
            TimeSpan window = TimeSpan.FromSeconds(60);
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 10, window: window, timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_twowindows";

            // Exhaust window 0
            await limiter.TryAcquireAsync(key, cost: 10, ct);

            // Advance time past 2 full windows (130 seconds)
            timeProvider.Advance(TimeSpan.FromSeconds(130));

            // Act
            RateLimitDecision decision = await limiter.TryAcquireAsync(key, cost: 10, ct);

            // Assert: Full capacity completely available
            Assert.True(decision.IsAllowed);
            Assert.Equal(0, decision.Remaining);
        }
    }

    public sealed class TheWeightedBound {
        private const string Policy = "api";
        private const string Client = "client";
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
        private static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task DeniedWeightedDebitNeverWritesOrExtendsAnExistingBucket() {
            FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            DistributedCounterTestContext store = new(clock);
            SlidingWindowRateLimiter limiter = new(store.Factory, Policy, 10, Window, clock);
            Assert.True((await limiter.TryAcquireAsync(Client, 10, Ct)).IsAllowed);
            clock.Advance(TimeSpan.FromSeconds(75));
            Assert.True((await limiter.TryAcquireAsync(Client, 1, Ct)).IsAllowed);
            CounterKey current = CurrentKey(store, clock, Client);
            Assert.Equal(TimeSpan.FromMinutes(2), await store.Storage.GetTtlAsync(current, Ct));
            clock.Advance(TimeSpan.FromSeconds(1));

            RateLimitDecision denied = await limiter.TryAcquireAsync(Client, 2, Ct);

            Assert.False(denied.IsAllowed);
            Assert.Equal(TimeSpan.FromSeconds(44), denied.RetryAfter);
            Assert.Equal(1, (await store.Storage.GetAsync(current, Ct)).Value);
            Assert.Equal(TimeSpan.FromSeconds(119), await store.Storage.GetTtlAsync(current, Ct));
            Assert.Equal(3, store.Storage.TryIncrementCallCount);
            Assert.Equal(0, store.Storage.AtomicIncrementCallCount);
            Assert.Equal(0, store.Storage.TryDecrementCallCount);
            Assert.True((await limiter.TryAcquireAsync(Client, 1, Ct)).IsAllowed);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task LostOrCanceledResponseAfterDebitIsNeverRetriedOrCompensated(bool cancel) {
            FakeTimeProvider clock = new();
            DistributedCounterTestContext store = new(clock);
            SlidingWindowRateLimiter limiter = new(store.Factory, Policy, 1, Window, clock);
            using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            store.Storage.SimulateTryIncrementResponseFailure(() => {
                if(!cancel) return new TimeoutException("Response lost after commit.");
                caller.Cancel();
                return new OperationCanceledException(caller.Token);
            });
            if(cancel)
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.TryAcquireAsync(Client, 1, caller.Token).AsTask());
            else
                await Assert.ThrowsAsync<TimeoutException>(() => limiter.TryAcquireAsync(Client, 1, caller.Token).AsTask());

            CounterKey current = CurrentKey(store, clock, Client);
            Assert.Equal(1, (await store.Storage.GetAsync(current, Ct)).Value);
            Assert.Equal(Window * 2, await store.Storage.GetTtlAsync(current, Ct));
            Assert.Equal(1, store.Storage.TryIncrementCallCount);
            Assert.Equal(0, store.Storage.TryDecrementCallCount);
            Assert.False((await limiter.TryAcquireAsync(Client, 1, Ct)).IsAllowed);
            Assert.Equal(2, store.Storage.TryIncrementCallCount);
        }

        [Fact]
        public async Task WeightedLastUnitHasExactlyOneWinnerAcrossIndependentFactoriesForFiftyRounds() {
            FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            DistributedCounterTestContext first = new(clock), second = new(clock) { Storage = first.Storage };
            SlidingWindowRateLimiter left = new(first.Factory, Policy, 10, Window, clock);
            SlidingWindowRateLimiter right = new(second.Factory, Policy, 10, Window, clock);
            string[] clients = Enumerable.Range(0, 50).Select(i => $"client-{i}").ToArray();
            foreach(string client in clients) Assert.True((await left.TryAcquireAsync(client, 10, Ct)).IsAllowed);
            clock.Advance(TimeSpan.FromSeconds(66));
            foreach(string client in clients) {
                TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<RateLimitDecision> leftTask = Compete(left);
                Task<RateLimitDecision> rightTask = Compete(right);
                start.SetResult(true);
                RateLimitDecision[] results = await Task.WhenAll(leftTask, rightTask);
                Assert.Single(results, result => result.IsAllowed);
                Assert.Single(results, result => result.RejectionReason == RateLimitRejectionReason.QuotaExceeded);
                Assert.Equal(1, (await first.Storage.GetAsync(CurrentKey(first, clock, client), Ct)).Value);

                Task<RateLimitDecision> Compete(SlidingWindowRateLimiter limiter) => Task.Run(async () => {
                    await start.Task.WaitAsync(Ct);
                    return await limiter.TryAcquireAsync(client, 1, Ct);
                }, Ct);
            }
            Assert.Equal(150, first.Storage.TryIncrementCallCount);
            Assert.Equal(0, first.Storage.TryDecrementCallCount);
        }

        [Fact]
        public async Task FullPreviousBucketLeavesNoBudgetAtExactBoundaryEvenWithLargeCosts() {
            FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            DistributedCounterTestContext store = new(clock);
            SlidingWindowRateLimiter limiter = new(store.Factory, Policy, int.MaxValue, Window, clock);
            Assert.True((await limiter.TryAcquireAsync(Client, int.MaxValue, Ct)).IsAllowed);
            clock.Advance(Window);
            Assert.False((await limiter.TryAcquireAsync(Client, 1, Ct)).IsAllowed);
            Assert.False(store.Storage.Snapshot.ContainsKey(CurrentKey(store, clock, Client).Value));
            clock.Advance(Window);
            Assert.True((await limiter.TryAcquireAsync(Client, int.MaxValue, Ct)).IsAllowed);
            Assert.Equal(2, store.Storage.TryIncrementCallCount);
        }

        [Fact]
        public async Task FactoryConfigurationFailureIsNotClassifiedAsAStoreFailure() {
            FakeTimeProvider clock = new();
            DistributedCounterTestContext store = new(clock);
            TimeoutException failure = new("Current counter resolution failed.");
            IStoreBackedRateLimitAlgorithm limiter = new SlidingWindowRateLimiter(
                new RejectSecondCounterCreation(store.Factory, failure), Policy, 1, Window, clock);
            int classified = 0;
            var thrown = await Assert.ThrowsAsync<TimeoutException>(() =>
                limiter.TryAcquireWithStoreFallbackAsync(Client, 1, _ => {
                    classified++;
                    return RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable);
                }, Ct).AsTask());
            Assert.Same(failure, thrown);
            Assert.Equal(0, classified);
            Assert.Equal(0, store.Storage.TryIncrementCallCount);
        }

        [Fact]
        public async Task ShippedInMemoryStorageSharesWeightedQuotaAcrossIndependentFactories() {
            FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
            ServiceCollection services = new();
            services.AddDistributedCounter(c => c.UseInMemory());
            using var owner = services.BuildServiceProvider();
            ICounterStorage shared = owner.GetRequiredService<ICounterStorage>();
            using var leftProvider = Provider(shared);
            using var rightProvider = Provider(shared);
            var leftFactory = leftProvider.GetRequiredService<IDistributedCounterFactory>();
            var rightFactory = rightProvider.GetRequiredService<IDistributedCounterFactory>();
            Assert.NotSame(leftFactory, rightFactory);
            SlidingWindowRateLimiter left = new(leftFactory, Policy, 10, Window, clock);
            SlidingWindowRateLimiter right = new(rightFactory, Policy, 10, Window, clock);
            string[] clients = Enumerable.Range(0, 50).Select(i => $"actual-memory-{i}").ToArray();
            foreach(string client in clients) Assert.True((await left.TryAcquireAsync(client, 10, Ct)).IsAllowed);
            clock.Advance(TimeSpan.FromSeconds(66));
            foreach(string client in clients) {
                TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<RateLimitDecision> first = Compete(left);
                Task<RateLimitDecision> second = Compete(right);
                start.SetResult(true);
                var results = await Task.WhenAll(first, second);
                Assert.Single(results, result => result.IsAllowed);
                Assert.Single(results, result => result.RejectionReason == RateLimitRejectionReason.QuotaExceeded);
                var counter = rightFactory.Create(Policy, $"{client}:{clock.GetUtcNow().UtcTicks / Window.Ticks}");
                Assert.Equal(CounterStrategy.Immediate, counter.Strategy);
                Assert.Equal(1, (await counter.GetValueAsync(Ct)).Value);

                Task<RateLimitDecision> Compete(SlidingWindowRateLimiter limiter) => Task.Run(async () => {
                    await start.Task.WaitAsync(Ct);
                    return await limiter.TryAcquireAsync(client, 1, Ct);
                }, Ct);
            }

            static ServiceProvider Provider(ICounterStorage storage) {
                ServiceCollection services = new();
                services.AddDistributedCounter(c => {
                    c.Services.AddSingleton(storage);
                    c.AddImmediateCounter(Policy);
                });
                return services.BuildServiceProvider();
            }
        }

        private sealed class RejectSecondCounterCreation(IDistributedCounterFactory inner, Exception failure) : IDistributedCounterFactory {
            private int _calls;
            public IDistributedCounter Create(string name) => inner.Create(name);
            public IDistributedCounter Create<TTag>() where TTag : notnull => inner.Create<TTag>();
            public IDistributedCounter Create<TKey>(string name, TKey key) where TKey : notnull =>
                ++this._calls == 2 ? throw failure : inner.Create(name, key);
            public IDistributedCounter Create<TTag, TKey>(TKey key) where TTag : notnull where TKey : notnull =>
                inner.Create<TTag, TKey>(key);
        }

        private static CounterKey CurrentKey(DistributedCounterTestContext context, TimeProvider clock, string client) =>
            context.KeyBuilder.Build(Policy, $"{client}:{clock.GetUtcNow().UtcTicks / Window.Ticks}", context.Options);
    }

    public sealed class TheCancellationBehavior {

        [Fact]
        public async Task GivenAlreadyCancelledToken_ThrowsOperationCanceledException() {
            DistributedCounterTestContext context = new();
            SlidingWindowRateLimiter limiter = new(context.Factory, "api", limit: 5, window: TimeSpan.FromMinutes(1));
            using CancellationTokenSource cts = new();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => limiter.TryAcquireAsync("client_precancelled", cost: 1, cts.Token).AsTask());
        }
    }

    public sealed class TheKeyAndPolicyIsolation {

        [Fact]
        public async Task SameKeyAcrossDifferentPolicies_MaintainsIndependentWindowBuckets() {
            // Arrange
            DistributedCounterTestContext context = new();
            SlidingWindowRateLimiter authLimiter = new(context.Factory, "auth_sliding", limit: 5, window: TimeSpan.FromMinutes(1));
            SlidingWindowRateLimiter searchLimiter = new(context.Factory, "search_sliding", limit: 10, window: TimeSpan.FromMinutes(1));
            CancellationToken ct = TestContext.Current.CancellationToken;
            string clientIp = "10.0.0.1";

            // Act: Exhaust auth
            await authLimiter.TryAcquireAsync(clientIp, cost: 5, ct);
            RateLimitDecision authDenied = await authLimiter.TryAcquireAsync(clientIp, cost: 1, ct);

            // Act: Search must still have full quota
            RateLimitDecision searchAllowed = await searchLimiter.TryAcquireAsync(clientIp, cost: 5, ct);

            // Assert
            Assert.False(authDenied.IsAllowed);
            Assert.True(searchAllowed.IsAllowed);
            Assert.Equal(5, searchAllowed.Remaining);
        }

        [Fact]
        public async Task DifferentKeysUnderSamePolicy_MaintainIndependentQuotas() {
            DistributedCounterTestContext context = new();
            SlidingWindowRateLimiter limiter = new(context.Factory, "shared_sliding", limit: 4, window: TimeSpan.FromMinutes(1));
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Exhaust key A
            await limiter.TryAcquireAsync("client_a", cost: 4, ct);
            RateLimitDecision aDenied = await limiter.TryAcquireAsync("client_a", cost: 1, ct);

            // Key B remains untouched
            RateLimitDecision bAllowed = await limiter.TryAcquireAsync("client_b", cost: 4, ct);

            Assert.False(aDenied.IsAllowed);
            Assert.True(bAllowed.IsAllowed);
            Assert.Equal(0, bAllowed.Remaining);
        }
    }
}