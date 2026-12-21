using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "Algorithms")]
[Trait("Feature", "AtomicFixedWindowTiers")]
public sealed class AtomicFixedWindowTierTests {
    private const string Root = "root";
    private const string Tenant = "tenant";
    private const string User = "user";
    private const string Identity = "account";
    private const string Bucket = "bucket";
    private const string Decorated = "decorated";
    private const string CompositeMixed = "composite-mixed";
    private const string CompositeFixed = "composite-fixed";
    private const string FailOpen = "fail-open";
    private const string Huge = "huge";
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly RateLimitTier[] Tiers = [new(Root, Identity), new(Tenant, Identity), new(User, Identity)];

    [Fact]
    public async Task LateTierDenialKeepsTheSameNamedBalancesAndDeadlinesWithoutChangingLegacySequentialBehavior() {
        FakeTimeProvider clock = new();
        using var provider = Provider(clock);
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        await factory.Create(Root, Identity).SetAsync(1, CounterExpiry.From(Window), Ct);
        await factory.Create(Tenant, Identity).SetAsync(2, CounterExpiry.From(Window * 2), Ct);
        await factory.Create(User, Identity).SetAsync(3, CounterExpiry.From(Window * 3), Ct);
        clock.Advance(TimeSpan.FromSeconds(10));
        var keys = Tiers.Select(tier => factory.Create(tier.PolicyName, tier.Key).Key).ToArray();
        var before = await Read(storage, keys);

        var atomic = await limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, cost: 1, Ct);

        Assert.Equal(User, atomic.RejectedPolicyName);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, atomic.Decision.RejectionReason);
        Assert.Null(atomic.Decision.RetryAfter);
        Assert.Equal(before, await Read(storage, keys));

        var sequential = await limiter.TryAcquireTiersAsync(Tiers, cost: 1, Ct);
        Assert.Equal(User, sequential.RejectedPolicyName);
        Assert.Equal(new long[] { 2, 3, 3 }, (await Read(storage, keys)).Select(x => x.Value));
        Assert.Equal(before.Select(x => x.Ttl), (await Read(storage, keys)).Select(x => x.Ttl));
    }

    [Fact]
    public async Task SuccessUsesEachPolicyWindowAndItsExistingCounterIdentity() {
        FakeTimeProvider clock = new();
        using var provider = Provider(clock);
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        Assert.True((await limiter.TryAcquireAsync(Root, Identity, 1, Ct)).IsAllowed);
        clock.Advance(TimeSpan.FromSeconds(10));

        var result = await limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, cost: 2, Ct);

        Assert.True(result.Decision.IsAllowed);
        Assert.Equal(1, result.Decision.Remaining);
        Assert.Null(result.RejectedPolicyName);
        var keys = Tiers.Select(tier => factory.Create(tier.PolicyName, tier.Key).Key).ToArray();
        Assert.Equal(new (long Value, TimeSpan? Ttl)[] {
            (3, Window - TimeSpan.FromSeconds(10)), (2, Window * 2), (2, Window * 3)
        }, await Read(storage, keys));
        Assert.True((await limiter.TryAcquireAsync(User, Identity, 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(User, Identity, 1, Ct)).IsAllowed);
    }

    [Theory]
    [InlineData(Bucket)]
    [InlineData(Decorated)]
    public async Task UnsupportedLatePolicyCannotConsumeEarlierLegs(string unsupported) {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var root = provider.GetRequiredService<IDistributedCounterFactory>().Create(Root, Identity);
        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], new(unsupported, Identity)], 1, Ct).AsTask());
        Assert.Equal(0, (await root.GetValueAsync(Ct)).Value);
    }

    [Fact]
    public async Task InvalidAndOversizedRequestsDoNotInstallAnyCounterDeadline() {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var store = provider.GetRequiredService<ICounterStorage>();
        var keys = Tiers.Select(tier => factory.Create(tier.PolicyName, tier.Key).Key).ToArray();
        await Assert.ThrowsAsync<KeyNotFoundException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], new("missing", Identity)], 1, Ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], new(Tenant, " ")], 1, Ct).AsTask());
        var rejected = await limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, cost: 4, Ct);
        Assert.Equal(User, rejected.RejectedPolicyName);
        Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, rejected.Decision.RejectionReason);
        var firstOversized = await limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, cost: 10, Ct);
        Assert.Equal(Root, firstOversized.RejectedPolicyName);
        Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, firstOversized.Decision.RejectionReason);
        foreach(var item in await Read(store, keys)) Assert.Equal((0L, (TimeSpan?)null), item);
    }

    [Fact]
    public async Task DifferentLogicalTiersResolvingToOnePhysicalKeyAreRejected() {
        using var provider = Provider(new FakeTimeProvider(), services => services.AddSingleton<ICounterKeyBuilder, AliasingKeys>());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        CounterKey root = factory.Create(Root, Identity).Key;
        Assert.Equal(root, factory.Create(Tenant, "different-identity").Key);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], new(Tenant, "different-identity")], 1, Ct).AsTask());
        Assert.Equal(0, (await provider.GetRequiredService<ICounterStorage>().GetAsync(root, Ct)).Value);
    }

    [Fact]
    public async Task BufferedLateLegIsNotFlushedAndAnAlternateImmediateStoreIsNotDebited() {
        using var alternate = Provider(new FakeTimeProvider());
        var secondStore = alternate.GetRequiredService<ICounterStorage>();
        using var provider = Provider(new FakeTimeProvider(), services => services.Configure<DistributedCounterOptions>(o => {
            o.Registrations[Tenant].StorageFactory = _ => secondStore;
            o.Registrations[User].Strategy = CounterStrategy.Buffered;
        }));
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var store = provider.GetRequiredService<ICounterStorage>();
        var root = factory.Create(Root, Identity);
        var other = factory.Create(Tenant, Identity);
        var buffered = factory.Create(User, Identity);
        await buffered.IncrementAsync(1, CounterExpiry.From(Window), Ct);

        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], Tiers[1]], 1, Ct).AsTask());
        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], Tiers[2]], 1, Ct).AsTask());

        Assert.Equal(0, (await store.GetAsync(root.Key, Ct)).Value);
        Assert.Equal(0, (await secondStore.GetAsync(other.Key, Ct)).Value);
        Assert.Equal(0, (await store.GetAsync(buffered.Key, Ct)).Value);
        Assert.Null(await store.GetTtlAsync(buffered.Key, Ct));
        await provider.GetRequiredService<IDistributedCounterService>().FlushAllAsync(Ct);
        Assert.Equal(1, (await store.GetAsync(buffered.Key, Ct)).Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WarmedPhysicalAliasCannotSubstituteAnotherRegistration(bool buffered) {
        using var alternate = Provider(new FakeTimeProvider());
        var alternateStore = alternate.GetRequiredService<ICounterStorage>();
        using var provider = Provider(new FakeTimeProvider(), services => {
            services.AddSingleton<ICounterKeyBuilder, PartialAliasingKeys>();
            services.Configure<DistributedCounterOptions>(options => {
                options.Registrations[User].StorageFactory = _ => alternateStore;
                if(buffered) options.Registrations[User].Strategy = CounterStrategy.Buffered;
            });
        });
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var store = provider.GetRequiredService<ICounterStorage>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var warmed = factory.Create(Tenant, Identity);
        await warmed.SetAsync(1, CounterExpiry.From(Window * 2), Ct);
        var earlier = factory.Create(Root, Identity);
        await earlier.SetAsync(1, CounterExpiry.From(Window), Ct);
        // Ordinary lookups preserve the cached handle; atomic preparation must verify its registration.
        Assert.Same(warmed, factory.Create(User, Identity));
        CounterKey[] keys = [earlier.Key, warmed.Key];
        var before = await Read(store, keys);

        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], Tiers[2]], 1, Ct).AsTask());

        Assert.Equal(before, await Read(store, keys));
        Assert.Equal(0, (await alternateStore.GetAsync(warmed.Key, Ct)).Value);
        Assert.Null(await alternateStore.GetTtlAsync(warmed.Key, Ct));
    }

    [Fact]
    public async Task SynchronizedOppositeOrdersHaveOneWinnerAndNeverChargeTheLosingSibling() {
        ContentionClock clock = new(Ct);
        using var provider = Provider(clock);
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        for(int round = 0; round < 50; round++) {
            string shared = $"shared-{round}", left = $"left-{round}", right = $"right-{round}";
            // User has capacity three; a cost-three request makes the shared leg exclusive for the round.
            RateLimitTier[] forward = [new(User, shared), new(Tenant, left)];
            RateLimitTier[] reverse = [new(Tenant, right), new(User, shared)];
            using Barrier preflight = new(2);
            clock.Preflight = preflight;
            RateLimitTierDecision[] outcomes;
            try {
                outcomes = await Task.WhenAll(Run(forward), Run(reverse));
            }
            finally {
                clock.Preflight = null;
            }

            bool leftWon = outcomes[0].Decision.IsAllowed;
            Assert.NotEqual(leftWon, outcomes[1].Decision.IsAllowed);
            Assert.Equal(User, outcomes[leftWon ? 1 : 0].RejectedPolicyName);
            CounterKey[] keys = [factory.Create(User, shared).Key, factory.Create(Tenant, left).Key, factory.Create(Tenant, right).Key];
            var snapshot = await Read(storage, keys);
            Assert.Equal((3L, (TimeSpan?)(Window * 3)), snapshot[0]);
            Assert.Equal(leftWon ? (3L, (TimeSpan?)(Window * 2)) : (0L, (TimeSpan?)null), snapshot[1]);
            Assert.Equal(leftWon ? (0L, (TimeSpan?)null) : (3L, (TimeSpan?)(Window * 2)), snapshot[2]);
        }

        Task<RateLimitTierDecision> Run(RateLimitTier[] tiers) =>
            Task.Run(async () => await limiter.TryAcquireAtomicFixedWindowTiersAsync(tiers, 3, Ct), Ct);
    }

    [Fact]
    public async Task LostCommitAcknowledgmentPropagatesWithoutRetryOrNoWriteDenial() {
        using var innerProvider = Provider(new FakeTimeProvider());
        var inner = Assert.IsAssignableFrom<IAtomicCounterGroupLimitStorage>(innerProvider.GetRequiredService<ICounterStorage>());
        var fault = new LostAcknowledgmentStorage(inner);
        using var provider = Provider(new FakeTimeProvider(), services => services.AddSingleton<ICounterStorage>(fault));
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var limiter = provider.GetRequiredService<IRateLimiter>();

        await Assert.ThrowsAsync<TimeoutException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, 1, Ct).AsTask());

        Assert.Equal(1, fault.Attempts);
        foreach(var tier in Tiers) {
            CounterKey key = factory.Create(tier.PolicyName, tier.Key).Key;
            Assert.Equal(1, (await inner.GetAsync(key, Ct)).Value);
        }
    }

    [Fact]
    public async Task InvalidShapeIsRejectedBeforeAnyTierIsCharged() {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        CounterKey root = factory.Create(Root, Identity).Key;
        CancellationToken ct = Ct;

        await Assert.ThrowsAnyAsync<ArgumentNullException>(() =>
            AtomicFixedWindowTierExtensions.TryAcquireAtomicFixedWindowTiersAsync(null!, Tiers, 1, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentNullException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync(null!, 1, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, 0, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, -1, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync([], 1, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync(new RateLimitTier[65], 1, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync([Tiers[0], default], 1, ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync([Tiers[0], new(" ", Identity)], 1, ct).AsTask());
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, 1, canceled.Token).AsTask());

        Assert.Equal(0, (await storage.GetAsync(root, ct)).Value);
        Assert.Null(await storage.GetTtlAsync(root, ct));
    }

    [Theory]
    [InlineData(CompositeMixed)]
    [InlineData(CompositeFixed)]
    [InlineData(FailOpen)]
    public async Task WrappedOrMixedPoliciesAreRejectedWithoutChargingAnyLeg(string unsupported) {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var root = provider.GetRequiredService<IDistributedCounterFactory>().Create(Root, Identity);
        var storage = provider.GetRequiredService<ICounterStorage>();

        await Assert.ThrowsAsync<NotSupportedException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], new(unsupported, Identity)], 1, Ct).AsTask());

        Assert.Equal(0, (await root.GetValueAsync(Ct)).Value);
        Assert.Null(await storage.GetTtlAsync(root.Key, Ct));
    }

    [Fact]
    public async Task OnePolicyWithDistinctKeysSharesTheSameAtomicBoundary() {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        RateLimitTier[] tiers = [new(User, "first"), new(User, "second")];

        RateLimitTierDecision result = await limiter.TryAcquireAtomicFixedWindowTiersAsync(tiers, 1, Ct);

        Assert.True(result.Decision.IsAllowed);
        Assert.Equal(2, result.Decision.Remaining);
        Assert.Null(result.RejectedPolicyName);
        CounterKey[] keys = tiers.Select(tier => factory.Create(tier.PolicyName, tier.Key).Key).ToArray();
        Assert.All(await Read(storage, keys), entry => Assert.Equal(1, entry.Value));
    }

    [Fact]
    public async Task DenyingTheFinalTierLeavesEarlierMissingCountersMissing() {
        FakeTimeProvider clock = new();
        using var provider = Provider(clock);
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        CounterKey user = factory.Create(User, Identity).Key;
        await storage.SetAsync(user, new CounterValue(3), CounterExpiry.From(Window * 3), Ct);
        clock.Advance(TimeSpan.FromSeconds(10));
        CounterKey root = factory.Create(Root, Identity).Key;
        var userBefore = await Read(storage, [user]);

        RateLimitTierDecision result = await limiter.TryAcquireAtomicFixedWindowTiersAsync([Tiers[0], Tiers[2]], 1, Ct);

        Assert.Equal(User, result.RejectedPolicyName);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, result.Decision.RejectionReason);
        Assert.Equal((0L, (TimeSpan?)null), (await Read(storage, [root]))[0]);
        Assert.Equal(userBefore, await Read(storage, [user]));
    }

    [Fact]
    public async Task ConcurrentConsumersAdmitExactlyTheCapacityWithoutPartialCharges() {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        const int consumers = 32;
        TaskCompletionSource<bool> start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        RateLimitTier[] tiers = [new(User, "contended")];

        Task<RateLimitTierDecision>[] tasks = Enumerable.Range(0, consumers).Select(_ => Task.Run(async () => {
            await start.Task;
            return await limiter.TryAcquireAtomicFixedWindowTiersAsync(tiers, 1, Ct);
        }, Ct)).ToArray();
        start.SetResult(true);
        RateLimitTierDecision[] outcomes = await Task.WhenAll(tasks);

        Assert.Equal(3, outcomes.Count(outcome => outcome.Decision.IsAllowed));
        foreach(RateLimitTierDecision denied in outcomes.Where(outcome => !outcome.Decision.IsAllowed)) {
            Assert.Equal(User, denied.RejectedPolicyName);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, denied.Decision.RejectionReason);
            Assert.Null(denied.Decision.RetryAfter);
        }
        CounterKey key = factory.Create(User, "contended").Key;
        Assert.Equal(3, (await storage.GetAsync(key, Ct)).Value);
        Assert.NotNull(await storage.GetTtlAsync(key, Ct));
    }

    [Fact]
    public async Task UnrepresentableExpiryIsRejectedBeforePublishingAnyTier() {
        using var provider = Provider(new FakeTimeProvider());
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        var storage = provider.GetRequiredService<ICounterStorage>();
        CounterKey root = factory.Create(Root, Identity).Key;
        CounterKey huge = factory.Create(Huge, Identity).Key;

        await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(() => limiter.TryAcquireAtomicFixedWindowTiersAsync(
            [Tiers[0], new(Huge, Identity)], 1, Ct).AsTask());

        Assert.Equal((0L, (TimeSpan?)null), (await Read(storage, [root]))[0]);
        Assert.Equal((0L, (TimeSpan?)null), (await Read(storage, [huge]))[0]);
    }

    [Fact]
    public async Task AnUnspecifiedProviderResultIsNotReportedAsAQuotaDenial() {
        using var provider = Provider(new FakeTimeProvider(), services => services.AddSingleton<ICounterStorage>(new UnspecifiedStorage()));
        var limiter = provider.GetRequiredService<IRateLimiter>();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            limiter.TryAcquireAtomicFixedWindowTiersAsync(Tiers, 1, Ct).AsTask());
    }

    private static async Task<(long Value, TimeSpan? Ttl)[]> Read(ICounterStorage store, CounterKey[] keys) {
        var snapshot = await store.GetManyAsync(keys, Ct);
        var entries = new (long, TimeSpan?)[keys.Length];
        for(int i = 0; i < keys.Length; i++)
            entries[i] = (snapshot[keys[i]].Value, await store.GetTtlAsync(keys[i], Ct));
        return entries;
    }

    private static ServiceProvider Provider(TimeProvider clock, Action<IServiceCollection>? configure = null) {
        ServiceCollection services = new();
        services.AddSingleton(clock);
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy(Root, p => p.UseFixedWindow(9, Window));
            rate.AddPolicy(Tenant, p => p.UseFixedWindow(8, Window * 2));
            rate.AddPolicy(User, p => p.UseFixedWindow(3, Window * 3));
            rate.AddPolicy(Bucket, p => p.UseTokenBucket(3, Window));
            rate.AddPolicy(Decorated, p => p.UseFixedWindow(3, Window).WithNegativeCaching());
            rate.AddPolicy(CompositeMixed, p => p.UseComposite(
                first => first.UseFixedWindow(9, Window),
                second => second.UseTokenBucket(3, Window)));
            rate.AddPolicy(CompositeFixed, p => p.UseComposite(
                first => first.UseFixedWindow(9, Window),
                second => second.UseFixedWindow(8, Window)));
            rate.AddPolicy(FailOpen, p => p.UseFixedWindow(3, Window).WithFailOpen());
            rate.AddPolicy(Huge, p => p.UseFixedWindow(9, TimeSpan.MaxValue));
        });
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class AliasingKeys : ICounterKeyBuilder {
        public CounterKey Build(string name, DistributedCounterOptions options) => new("alias");
        public CounterKey Build<TKey>(string name, TKey key, DistributedCounterOptions options) => new("alias");
        public CounterKey Build<TTag>(string name, DistributedCounterOptions options) => new("alias");
        public CounterKey Build<TTag, TKey>(TKey key, DistributedCounterOptions options) => new("alias");
    }

    private sealed class PartialAliasingKeys : ICounterKeyBuilder {
        public CounterKey Build(string name, DistributedCounterOptions options) => Key(name);
        public CounterKey Build<TKey>(string name, TKey key, DistributedCounterOptions options) => Key(name);
        public CounterKey Build<TTag>(string name, DistributedCounterOptions options) => Key(name);
        public CounterKey Build<TTag, TKey>(TKey key, DistributedCounterOptions options) => Key(typeof(TTag).Name);
        private static CounterKey Key(string name) => new(name is Tenant or User ? "shared-physical" : name);
    }

    private sealed class LostAcknowledgmentStorage(IAtomicCounterGroupLimitStorage inner) : IAtomicCounterGroupLimitStorage {
        public int Attempts { get; private set; }

        public async ValueTask<CounterGroupLimitResult> TryIncrementAtomicallyAsync(ReadOnlyMemory<CounterLimitUpdate> updates,
            Memory<CounterValue> destination, CancellationToken ct) {
            this.Attempts++;
            Assert.True((await inner.TryIncrementAtomicallyAsync(updates, destination, ct)).IsAllowed);
            throw new TimeoutException("Fixture lost the acknowledgment after a real in-memory group commit.");
        }

        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minimum, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expected, CounterValue value, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> values, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DeleteAsync(CounterKey key, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> values, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class UnspecifiedStorage : IAtomicCounterGroupLimitStorage {
        public ValueTask<CounterGroupLimitResult> TryIncrementAtomicallyAsync(ReadOnlyMemory<CounterLimitUpdate> updates,
            Memory<CounterValue> destination, CancellationToken ct) => ValueTask.FromResult<CounterGroupLimitResult>(default);

        public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minimum, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> TryCompareExchangeAsync(CounterKey key, CounterValue expected, CounterValue value, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> values, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask DeleteAsync(CounterKey key, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> values, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class ContentionClock(CancellationToken ct) : TimeProvider {
        internal Barrier? Preflight { get; set; }

        public override DateTimeOffset GetUtcNow() {
            if(Preflight is { } barrier && !barrier.SignalAndWait(TimeSpan.FromSeconds(10), ct))
                throw new TimeoutException("Both contenders did not enter storage preflight before the deadline.");
            return DateTimeOffset.UnixEpoch;
        }
    }
}
