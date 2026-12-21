using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics.Metrics;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "PartitionedPolicies")]
public sealed class PartitionedRateLimiterTests {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record Request(string Tenant, int User = 1, string Locale = "en");
    private sealed class Marker;

    private static ServiceProvider Create(Action<IPartitionedRateLimitPolicyBuilder<Request>> configure, FakeTimeProvider? clock = null) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock ?? new FakeTimeProvider());
        services.AddWiaojRateLimiting().AddPartitionedPolicy(configure);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static IPartitionedRateLimiter<Request> Resolve(IServiceProvider provider) =>
        provider.GetRequiredService<IPartitionedRateLimiter<Request>>();

    [Fact]
    public async Task RootOnly_AndRequestRegistrations_HaveIndependentState() {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        var builder = services.AddWiaojRateLimiting()
            .AddPolicy("catalog", p => p.UseTokenBucket(1, Window))
            .AddPolicy<Request>(p => p.UseTokenBucket(1, Window))
            .AddPartitionedPolicy<Request>(p => p.UseTokenBucket(2, Window));
        builder.AddPartitionedPolicy<string>().UseTokenBucket(1, Window);
        using var provider = services.BuildServiceProvider(validateScopes: true);

        Assert.True((await Resolve(provider).TryAcquireAsync(new("A"), 2, Ct)).IsAllowed);
        Assert.False((await Resolve(provider).TryAcquireAsync(new("B"), 1, Ct)).IsAllowed);
        Assert.True((await provider.GetRequiredService<IPartitionedRateLimiter<string>>().TryAcquireAsync("B", 1, Ct)).IsAllowed);
        Assert.True((await provider.GetRequiredService<IRateLimiter>().TryAcquireAsync("catalog", "B", 1, Ct)).IsAllowed);
        var result = await provider.GetRequiredService<IRequestLimiter<Request>>().TryAcquireAsync(new("B"), 1, Ct);
        Assert.True(result.TryGetValue(out IConcurrencyPermit? permit));
        permit.Dispose();
    }

    [Fact]
    public async Task NestedUser_IsTenantLocal_WhileSiblingUserSpansTenants() {
        using var provider = Create(root => {
            root.PartitionBy(x => x.Tenant, tenant => {
                tenant.PartitionBy(x => x.User, user => user.UseTokenBucket(1, Window));
                tenant.UseTokenBucket(3, Window);
            });
            root.PartitionBy(x => x.User, user => user.UseTokenBucket(2, Window));
            root.UseTokenBucket(5, Window);
        });
        var limiter = Resolve(provider);
        Assert.Equal(0, (await limiter.TryAcquireAsync(new("A"), 1, Ct)).Remaining);
        Assert.False((await limiter.TryAcquireAsync(new("A"), 1, Ct)).IsAllowed);
        Assert.True((await limiter.TryAcquireAsync(new("B"), 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new("C"), 1, Ct)).IsAllowed);
        Assert.True((await limiter.TryAcquireAsync(new("A", 2), 1, Ct)).IsAllowed);
        // All five earlier attempts charged the root, including both denials.
        Assert.False((await limiter.TryAcquireAsync(new("D", 3), 1, Ct)).IsAllowed);
    }

    [Fact]
    public async Task EqualSiblingValues_AreDistinct_AndTenantDenialStopsDescendants() {
        FakeTimeProvider clock = new();
        using var provider = Create(root => {
            root.PartitionBy(x => x.Tenant, p => p.UseTokenBucket(1, Window));
            root.PartitionBy(x => x.Tenant, p => p.UseTokenBucket(1, Window));
            root.PartitionBy(x => x.User, p => p.UseTokenBucket(1, Window));
        }, clock);
        var limiter = Resolve(provider);
        Assert.True((await limiter.TryAcquireAsync(new("A"), 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new("A", 2), 1, Ct)).IsAllowed);
        Assert.True((await limiter.TryAcquireAsync(new("B", 2), 1, Ct)).IsAllowed);
        clock.Advance(Window);
        Assert.Equal(6, limiter.PruneIdle());
    }

    [Fact]
    public async Task TupleAndPath_AreFramedAndOrdinal() {
        using var provider = Create(root => root.PartitionBy(x => x.Tenant)
            .PartitionBy(x => (x.User, x.Locale)).UseTokenBucket(1, Window));
        var limiter = Resolve(provider);
        foreach(Request request in new Request[] { new("a:1", 1, "b"), new("a", 1, "1:b"), new("a", 1, "é"),
            new("a", 1, "e\u0301"), new("A", 1, "é"), new("a", 2, "é"), new(new string('é', 128)) }) {
            Assert.True((await limiter.TryAcquireAsync(request, 1, Ct)).IsAllowed);
            Assert.False((await limiter.TryAcquireAsync(request, 1, Ct)).IsAllowed);
        }
    }

    [Fact]
    public void Encoding_MatchesIndependentSha256Vector() {
        string root = PartitionKey.Root("catalog");
        string tenant = PartitionKey.Child(root, 1, "A");
        Assert.Equal("425DF6D71D4B6E57F6169BE225B0E03634053AC0CAD036D4D487B464250D06E6",
            PartitionKey.Child(tenant, 2, (1, "tr")));
        Assert.NotEqual(tenant, PartitionKey.Child(root, 2, "A"));
        Assert.NotEqual(tenant, PartitionKey.Child(PartitionKey.Root("other"), 1, "A"));
        Assert.NotEqual(PartitionKey.Child(root, 1, ("a:b", "c")), PartitionKey.Child(root, 1, ("a", "b:c")));
        Assert.NotEqual(PartitionKey.Child(root, 1, 1), PartitionKey.Child(root, 1, 1L));
    }

    [Fact]
    public void TypedSelectors_MatchDocumentedChildEncoding() {
        Request request = new("A", 7, "tr");
        Guid id = Guid.NewGuid();
        PartitionRule<Request, object>[] rules = [
            new(-1, null, new object(), null),
            new(0, PartitionKey.Selector<Request, string>(x => x.Tenant), new object(), null),
            new(1, PartitionKey.Selector<Request, int>(x => x.User), new object(), null),
            new(2, PartitionKey.Selector<Request, long>(x => x.User), new object(), null),
            new(3, PartitionKey.Selector<Request, Guid>(_ => id), new object(), null),
            new(4, PartitionKey.Selector<Request, (int, string)>(x => (x.User, x.Locale)), new object(), null),
        ];
        string root = PartitionKey.Root("catalog");
        string?[] keys = PartitionKey.Resolve(root, rules, request);
        Assert.Equal(PartitionKey.Child(root, 1, "A"), keys[1]);
        Assert.Equal(PartitionKey.Child(keys[1]!, 2, 7), keys[2]);
        Assert.Equal(PartitionKey.Child(keys[2]!, 3, 7L), keys[3]);
        Assert.Equal(PartitionKey.Child(keys[3]!, 4, id), keys[4]);
        Assert.Equal(PartitionKey.Child(keys[4]!, 5, (7, "tr")), keys[5]);
    }

    [Fact]
    public async Task LateInvalidSelector_AndCancellation_NeverChargeEarlierScopes() {
        using var provider = Create(root => {
            root.UseTokenBucket(1, Window);
            root.PartitionBy(x => x.Tenant, tenant => tenant.UseTokenBucket(1, Window));
            root.PartitionBy(x => (x.User, x.Locale), p => p.UseTokenBucket(1, Window));
        });
        var limiter = Resolve(provider);
        foreach(string invalid in new[] { null!, "", " ", "\ud800", new string('é', 129) }) {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => limiter.TryAcquireAsync(new("A", 1, invalid), 1, Ct).AsTask());
        }
        await Assert.ThrowsAnyAsync<ArgumentException>(() => limiter.TryAcquireAsync(null!, 1, Ct).AsTask());
        await Assert.ThrowsAnyAsync<ArgumentException>(() => limiter.TryAcquireAsync(new("A"), 0, Ct).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => limiter.TryAcquireAsync(new("A"), 1, new(true)).AsTask());
        Assert.True((await limiter.TryAcquireAsync(new("A"), 1, Ct)).IsAllowed);
    }

    [Fact]
    public void Configuration_RejectsInvalidTreesAndDuplicateRegistrations() {
        var builder = new ServiceCollection().AddWiaojRateLimiting();
        void Add(Action<IPartitionedRateLimitPolicyBuilder<Request>> configure) => builder.AddPartitionedPolicy(configure);
        Assert.Throws<InvalidOperationException>(() => Add(_ => { }));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.UseTokenBucket(1, Window).PartitionBy(x => x.User)));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.UseTokenBucket(1, Window).UseTokenBucket(2, Window)));
        Assert.ThrowsAny<ArgumentException>(() => Add(p => p.PartitionBy(x => x)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Add(p => p.UseTokenBucket(1, Window, 0)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Add(p => p.UseTokenBucket(0, Window)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => Add(p => p.UseTokenBucket(1, TimeSpan.Zero)));
        Assert.Throws<InvalidOperationException>(() => Add(p => {
            for(int i = 0; i < 9; i++) {
                p = p.PartitionBy(x => x.User);
            }
            p.UseTokenBucket(1, Window);
        }));
        Assert.Throws<InvalidOperationException>(() => Add(p => {
            for(int i = 0; i < 64; i++) {
                p.PartitionBy(x => x.User).UseTokenBucket(1, Window);
            }
        }));
        IPartitionedRateLimitPolicyBuilder<Request>? saved = null;
        Add(p => saved = p.UseTokenBucket(1, Window));
        Assert.Throws<InvalidOperationException>(() => saved!.PartitionBy(x => x.User));
        Assert.Throws<InvalidOperationException>(() => Add(p => p.UseTokenBucket(1, Window)));
    }

    [Fact]
    public async Task ProviderCallback_UsesSingletonsOnce_AndHonorsScopeValidation() {
        ServiceCollection services = new();
        services.AddScoped<Marker>();
        int calls = 0;
        services.AddWiaojRateLimiting()
            .AddPartitionedPolicy<Request>((sp, p) => {
                calls++;
                Assert.Same(TimeProvider.System, sp.GetRequiredService<TimeProvider>());
                p.UseTokenBucket(10, Window);
            })
            .AddPartitionedPolicy<string>((sp, _) => sp.GetRequiredService<Marker>())
            .AddPartitionedPolicy<int>((_, _) => { });
        using var provider = services.BuildServiceProvider(validateScopes: true);
        Assert.Equal(0, calls);
        using var scope = provider.CreateScope();
        var limiter = Resolve(scope.ServiceProvider);
        Assert.Same(limiter, Resolve(provider));
        await limiter.TryAcquireAsync(new("A"), 1, Ct);
        await limiter.TryAcquireAsync(new("B"), 1, Ct);
        Assert.Equal(1, calls);
        Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IPartitionedRateLimiter<string>>());
        Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<IPartitionedRateLimiter<int>>());
    }

    [Fact]
    public async Task Fanout_BoundsEachRule_PreservesLiveChildrenAndReclaimsIdleState() {
        FakeTimeProvider clock = new();
        using var provider = Create(root => root.PartitionBy(x => x.Tenant, tenant => {
            tenant.UseTokenBucket(5000, Window, 4);
            tenant.PartitionBy(x => x.User, user => {
                user.UseTokenBucket(5000, Window, 32);
                user.PartitionBy(x => x.Locale).UseTokenBucket(1, Window * 2, 128);
            });
        }), clock);
        var limiter = Resolve(provider);
        int allowed = 0;
        for(int i = 0; i < 4096; i++) {
            if((await limiter.TryAcquireAsync(new($"T{i % 8}", i % 128, $"D{i}"), 1, Ct)).IsAllowed) {
                allowed++;
            }
        }
        Assert.Equal(128, allowed);
        Assert.Equal(0, limiter.PruneIdle());
        clock.Advance(Window);
        Assert.Equal(4 + 32, limiter.PruneIdle());
        Assert.False((await limiter.TryAcquireAsync(new("T0", 0, "D0"), 1, Ct)).IsAllowed);
        clock.Advance(Window);
        Assert.Equal(128 + 2, limiter.PruneIdle());
        Assert.Equal(0, limiter.PruneIdle());
    }

    [Fact]
    public async Task Saturation_ProtectsLiveBuckets_AndExpiredSlotIsReusedAutomatically() {
        FakeTimeProvider clock = new();
        using var provider = Create(p => p.PartitionBy(x => x.Tenant).UseTokenBucket(2, Window, 1), clock);
        var limiter = Resolve(provider);
        Assert.True((await limiter.TryAcquireAsync(new("A"), 2, Ct)).IsAllowed);
        clock.Advance(Window / 2);
        Assert.Equal(RateLimitDecision.Denied(RateLimitRejectionReason.PartitionLimitReached, Window / 2), await limiter.TryAcquireAsync(new("B"), 1, Ct));
        Assert.True((await limiter.TryAcquireAsync(new("A"), 1, Ct)).IsAllowed);
        clock.Advance(Window);
        Assert.True((await limiter.TryAcquireAsync(new("B"), 2, Ct)).IsAllowed);
    }

    [Fact]
    public async Task Metrics_CountFinalDecisionsAndAcceptedCostOnce() {
        var events = await CaptureMetrics();
        Assert.Equal(1, events[("rate_limit.decisions", "allowed")]);
        Assert.Equal(2, events[("rate_limit.decisions", "denied")]);
        Assert.Equal(2, events[("rate_limit.cost.consumed", null)]);
        Assert.Equal(1, events[("reason", "QuotaExceeded")]);
        Assert.Equal(1, events[("reason", "PartitionLimitReached")]);
    }

    [Fact]
    public async Task Metrics_TagPartitionEventsWithPolicy() {
        var events = await CaptureMetrics();
        Assert.Equal(1, events[("rate_limit.partition.events", "saturated")]);
        Assert.Equal(3, events[("rate_limit.partition.events", "pruned")]);
    }

    private static async Task<Dictionary<(string Name, string? Outcome), long>> CaptureMetrics() {
        const string secret = "private-tenant-id";
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting().AddPartitionedPolicy<Request>(root => {
            root.UseTokenBucket(12, Window);
            root.PartitionBy(x => x.Tenant).UseTokenBucket(6, Window, 1)
                .PartitionBy(x => x.User).UseTokenBucket(2, Window);
        });
        using var provider = services.BuildServiceProvider();
        var limiter = Resolve(provider);
        Dictionary<(string Name, string? Outcome), long> events = [];
        using MeterListener listener = new() {
            InstrumentPublished = (instrument, l) => {
                if(instrument.Meter.Name == "Wiaoj.RateLimiting") {
                    l.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => {
            string? owner = null, outcome = null;
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy") owner = tag.Value as string;
                if(tag.Key is "rate_limit.outcome" or "rate_limit.decision") outcome = tag.Value as string;
            }
            if(owner != nameof(Request)) return;
            if(outcome == "denied") {
                string? reason = null;
                foreach(var tag in tags) {
                    if(tag.Key == "rate_limit.rejection_reason") reason = tag.Value as string;
                }
                events[("reason", reason)] = 1;
            }
            foreach(var tag in tags) {
                Assert.DoesNotContain(secret, tag.Value?.ToString() ?? "");
            }
            var key = (instrument.Name, outcome);
            events[key] = events.GetValueOrDefault(key) + value;
        });
        listener.Start();
        Assert.True((await limiter.TryAcquireAsync(new(secret), 2, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new(secret), 2, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new("other"), 2, Ct)).IsAllowed);
        clock.Advance(Window);
        Assert.Equal(3, limiter.PruneIdle());
        return events;
    }

    [Fact]
    public void Recharge_DoesNotRetainSecondEqualKey() {
        BoundedTokenBuckets buckets = new("recharge", new(2, Window, 1), new FakeTimeProvider());
        WeakReference duplicate = Recharge(buckets);
        GC.Collect();
        Assert.False(duplicate.IsAlive);
        GC.KeepAlive(buckets);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference Recharge(BoundedTokenBuckets buckets) {
            string key = new('a', 64);
            Assert.True(buckets.Charge(new string('a', 64), 1).IsAllowed);
            Assert.True(buckets.Charge(key, 1).IsAllowed);
            return new WeakReference(key);
        }
    }

    [Fact]
    public async Task OversizedCost_ReportsRefillWithoutReservingOrRefreshingKeys() {
        FakeTimeProvider clock = new();
        using var provider = Create(p => p.PartitionBy(x => x.Tenant).UseTokenBucket(2, Window, 1), clock);
        var limiter = Resolve(provider);
        Assert.Equal(RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2), await limiter.TryAcquireAsync(new("B"), 3, Ct));
        Assert.True((await limiter.TryAcquireAsync(new("A"), 2, Ct)).IsAllowed);
        Assert.Equal(RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: 2), await limiter.TryAcquireAsync(new("B"), 3, Ct));
        Assert.Equal(RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: 0), await limiter.TryAcquireAsync(new("A"), 3, Ct));
        clock.Advance(Window / 2);
        Assert.Equal(RateLimitDecision.Denied(RateLimitRejectionReason.CostExceedsCapacity, remaining: 1), await limiter.TryAcquireAsync(new("A"), 3, Ct));
        clock.Advance(Window / 2);
        Assert.Equal(1, limiter.PruneIdle());
    }

    [Fact]
    public async Task MaximumWindow_DenialIsRepresentable() {
        using var provider = Create(p => p.UseTokenBucket(1, TimeSpan.MaxValue));
        var limiter = Resolve(provider);
        Assert.True((await limiter.TryAcquireAsync(new("A"), 1, Ct)).IsAllowed);
        Assert.Equal(TimeSpan.MaxValue, (await limiter.TryAcquireAsync(new("A"), 1, Ct)).RetryAfter);
    }

    [Fact]
    public async Task ConcurrentPruneAndReacquire_AdmitOnePerWindow() {
        FakeTimeProvider clock = new();
        using var provider = Create(p => p.PartitionBy(x => x.Tenant).UseTokenBucket(1, Window, 1), clock);
        var limiter = Resolve(provider);
        for(int round = 0; round < 50; round++) {
            clock.Advance(Window);
            int allowed = 0;
            await Parallel.ForAsync(0, 64, Ct, async (i, ct) => {
                if(i % 2 == 0) {
                    limiter.PruneIdle();
                }
                if((await limiter.TryAcquireAsync(new("A"), 1, ct)).IsAllowed) {
                    Interlocked.Increment(ref allowed);
                }
            });
            Assert.Equal(1, allowed);
            Assert.False((await limiter.TryAcquireAsync(new("B"), 1, Ct)).IsAllowed);
        }
    }
}
