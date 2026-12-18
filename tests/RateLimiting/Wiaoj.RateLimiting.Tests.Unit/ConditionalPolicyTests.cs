using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "ConditionalPolicies")]
public sealed class ConditionalPolicyTests {
    private sealed record Write(string Tenant, int Catalog = 1, bool Bootstrap = false, bool Import = false);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private static ServiceProvider Create(Action<IConcurrencyPolicyBuilder<Write>> configure) {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddKeyedConcurrencyPolicy("writes", configure);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static IConcurrencyLimiter<Write> Resolve(IServiceProvider provider) =>
        provider.GetRequiredKeyedService<IConcurrencyLimiter<Write>>("writes");

    private static IConcurrencyPermit Grant(ConcurrencyAcquisition result) =>
        result is IConcurrencyPermit permit ? permit : throw new InvalidOperationException("Expected a permit.");

    private static void Refused(ConcurrencyAcquisition result) =>
        Assert.True(result is RateLimitRejection { Reason: RateLimitRejectionReason.ConcurrencyLimitReached, RetryAfter: null });

    [Fact]
    public void BootstrapDenialLeavesAllOtherSlotsAvailable() {
        using var provider = Create(root => {
            root.MaxConcurrency(8);
            root.PartitionBy(x => x.Tenant, tenant => {
                tenant.MaxConcurrency(2);
                tenant.PartitionBy(x => x.Catalog).MaxConcurrency(1);
            });
            // Evaluate the shared constraint last to exercise a late rejection.
            root.When(x => x.Bootstrap, b => b.MaxConcurrency(1));
        });
        var limiter = Resolve(provider);
        using var a = Grant(limiter.TryAcquire(new("A", Bootstrap: true), Ct));
        Refused(limiter.TryAcquire(new("B", Bootstrap: true), Ct));
        using var b = Grant(limiter.TryAcquire(new("B"), Ct));
        Refused(limiter.TryAcquire(new("B"), Ct));
        using var b2 = Grant(limiter.TryAcquire(new("B", 2), Ct));
        Refused(limiter.TryAcquire(new("B", 3), Ct));
        using var a2 = Grant(limiter.TryAcquire(new("A", 2), Ct));
        using var c = Grant(limiter.TryAcquire(new("C"), Ct));
        using var c2 = Grant(limiter.TryAcquire(new("C", 2), Ct));
        using var d = Grant(limiter.TryAcquire(new("D"), Ct));
        using var d2 = Grant(limiter.TryAcquire(new("D", 2), Ct));
        Refused(limiter.TryAcquire(new("E"), Ct));
        a.Dispose();
        using var next = Grant(limiter.TryAcquire(new("E", Bootstrap: true), Ct));
    }

    [Fact]
    public void NestedRulesInheritTheirPathAndOverlappingBranchesAreAdditive() {
        using var provider = Create(p => {
            p.PartitionBy(x => x.Tenant, tenant => {
                tenant.When(x => x.Bootstrap, b => b.MaxConcurrency(1));
                tenant.When(x => x.Import, b => b.MaxConcurrency(1));
            });
        });
        var limiter = Resolve(provider);
        using var both = Grant(limiter.TryAcquire(new("A", 1, true, true), Ct));
        Refused(limiter.TryAcquire(new("A", 2, true), Ct));
        Refused(limiter.TryAcquire(new("A", 3, Import: true), Ct));
        using var other = Grant(limiter.TryAcquire(new("B", 1, true, true), Ct));
        using var ordinary = Grant(limiter.TryAcquire(new("A"), Ct));
        both.Dispose();
        using var one = Grant(limiter.TryAcquire(new("A", Bootstrap: true), Ct));
        using var two = Grant(limiter.TryAcquire(new("A", Import: true), Ct));
    }

    [Fact]
    public void FalseSubtreeSkipsPredicatesAndSelectorsButNotLaterSiblings() {
        int predicates = 0, keys = 0;
        using var provider = Create(root => {
            root.When(x => x.Bootstrap, branch => branch.When(x => {
                predicates++;
                return x.Import;
            }, nested => nested.PartitionBy(x => {
                keys++;
                return x.Tenant;
            }).MaxConcurrency(1, 1)));
            root.PartitionBy(x => x.Catalog).MaxConcurrency(1);
        });
        var limiter = Resolve(provider);
        using var a = Grant(limiter.TryAcquire(new(" "), Ct));
        Refused(limiter.TryAcquire(new("B"), Ct));
        Assert.Equal((0, 0), (predicates, keys));
        using var b = Grant(limiter.TryAcquire(new("B", 2, true, true), Ct));
        Assert.Equal((1, 1), (predicates, keys));
        b.Dispose();
        Assert.Equal((1, 1), (predicates, keys));
    }

    [Fact]
    public void ConditionOnlyPolicyReleasesExactlyTheSnapshotThatMatched() {
        bool enabled = false;
        using var provider = Create(p => p.When(_ => enabled, b => b.MaxConcurrency(1)));
        var limiter = Resolve(provider);
        using var skipped = Grant(limiter.TryAcquire(new("A"), Ct));
        enabled = true;
        var held = Grant(limiter.TryAcquire(new("A"), Ct));
        skipped.Dispose();
        Refused(limiter.TryAcquire(new("B"), Ct));
        enabled = false;
        held.Dispose();
        enabled = true;
        using var next = Grant(limiter.TryAcquire(new("B"), Ct));
    }

    [Fact]
    public async Task LatePredicateFailurePrecedesBothReservationsAndDebits() {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        bool Match(Write request) => request.Bootstrap ? throw new FormatException() : false;
        services.AddWiaojRateLimiting()
            .AddKeyedConcurrencyPolicy<Write>("writes", p => p.MaxConcurrency(1).When(Match, b => b.MaxConcurrency(1)))
            .AddKeyedPartitionedPolicy<Write>("writes", p => p.UseTokenBucket(1, Window).When(Match, b => b.UseTokenBucket(1, Window)));
        using var provider = services.BuildServiceProvider();
        var concurrency = Resolve(provider);
        var quota = provider.GetRequiredKeyedService<IPartitionedRateLimiter<Write>>("writes");
        Write bad = new("A", Bootstrap: true);
        Assert.Throws<FormatException>(() => concurrency.TryAcquire(bad, Ct));
        await Assert.ThrowsAsync<FormatException>(() => quota.TryAcquireAsync(bad, 1, Ct).AsTask());
        using var permit = Grant(concurrency.TryAcquire(new("B"), Ct));
        Assert.True((await quota.TryAcquireAsync(new("B"), 1, Ct)).IsAllowed);
    }

    [Fact]
    public async Task ConditionalBucketsSkipFalseKeysAndRetainEarlierDebits() {
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting().AddKeyedPartitionedPolicy<Write>("time", root => {
            root.UseTokenBucket(4, Window);
            root.When(x => x.Bootstrap, b => b.UseTokenBucket(2, Window)
                .PartitionBy(x => x.Tenant).When(x => x.Import, t => t.UseTokenBucket(1, Window, 1)));
        });
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredKeyedService<IPartitionedRateLimiter<Write>>("time");
        Assert.Equal(3, (await limiter.TryAcquireAsync(new(" "), 1, Ct)).Remaining);
        Assert.True((await limiter.TryAcquireAsync(new("A", 1, true, true), 1, Ct)).IsAllowed);
        Assert.True(await limiter.TryAcquireAsync(new("A", 1, true, true), 1, Ct) is
            RateLimitRejection { Reason: RateLimitRejectionReason.QuotaExceeded });
        Assert.False((await limiter.TryAcquireAsync(new("B", Bootstrap: true), 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new("B"), 1, Ct)).IsAllowed);
        clock.Advance(Window);
        Assert.Equal(3, limiter.PruneIdle());
    }

    [Fact]
    public async Task NoApplicableBucketHasUnknownBalanceAndTracksNoKeys() {
        FakeTimeProvider clock = new();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting().AddKeyedPartitionedPolicy<Write>("time",
            root => root.When(x => x.Import, branch => branch.PartitionBy(x => x.Tenant).UseTokenBucket(1, Window, 1)));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredKeyedService<IPartitionedRateLimiter<Write>>("time");
        Assert.Equal(RateLimitDecision.Allowed(), await limiter.TryAcquireAsync(new(" "), 1, Ct));
        clock.Advance(Window);
        Assert.Equal(0, limiter.PruneIdle());
    }

    [Fact]
    public async Task ConcurrentBootstrapGrantsOneAcrossTenantsAndPreservesOrdinaryCapacity() {
        using var provider = Create(root => {
            root.MaxConcurrency(8);
            root.When(x => x.Bootstrap, b => b.MaxConcurrency(1));
            root.PartitionBy(x => x.Tenant).MaxConcurrency(2, 8);
        });
        var limiter = Resolve(provider);
        for(int round = 0; round < 50; round++) {
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = Enumerable.Range(0, 32).Select(async i => {
                await start.Task;
                return limiter.TryAcquire(new($"{round}-{i}", Bootstrap: true), Ct);
            }).ToArray();
            start.SetResult();
            var results = await Task.WhenAll(attempts);
            var winner = Assert.Single(results, r => r is IConcurrencyPermit);
            foreach(var rejected in results.Where(r => r is RateLimitRejection)) Refused(rejected);
            var ordinary = Enumerable.Range(0, 7).Select(i => Grant(limiter.TryAcquire(new($"normal-{i}"), Ct))).ToArray();
            Refused(limiter.TryAcquire(new("overflow"), Ct));
            await Parallel.ForAsync(0, 16, Ct, (_, _) => {
                Grant(winner).Dispose();
                return ValueTask.CompletedTask;
            });
            using var next = Grant(limiter.TryAcquire(new("next", Bootstrap: true), Ct));
            foreach(var permit in ordinary) permit.Dispose();
        }
    }

    [Fact]
    public async Task NestedTimeConditionSharesOnlyItsOwnAncestorPath() {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddWiaojRateLimiting().AddKeyedPartitionedPolicy<Write>("time", p =>
            p.PartitionBy(x => x.Tenant).When(x => x.Bootstrap, b => b.UseTokenBucket(1, Window)));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredKeyedService<IPartitionedRateLimiter<Write>>("time");
        Assert.True((await limiter.TryAcquireAsync(new("A", 1, true), 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new("A", 2, true), 1, Ct)).IsAllowed);
        Assert.True((await limiter.TryAcquireAsync(new("B", 1, true), 1, Ct)).IsAllowed);
        Assert.Equal(RateLimitDecision.Allowed(), await limiter.TryAcquireAsync(new("A"), 1, Ct));
    }

    [Fact]
    public async Task CancellationInPredicatePrecedesMutationEvenOnFalseBranch() {
        using CancellationTokenSource canceled = new();
        bool Skip(Write x) {
            if(x.Bootstrap) canceled.Cancel();
            return false;
        }
        using var provider = Create(p => p.MaxConcurrency(1).When(Skip, b => b.MaxConcurrency(1)));
        var limiter = Resolve(provider);
        Assert.Throws<OperationCanceledException>(() => limiter.TryAcquire(new("A", Bootstrap: true), canceled.Token));
        using var permit = Grant(limiter.TryAcquire(new("B"), Ct));

        using CancellationTokenSource quotaCanceled = new();
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddKeyedPartitionedPolicy<Write>("time", p => p.When(_ => {
            quotaCanceled.Cancel();
            return false;
        }, b => b.UseTokenBucket(1, Window)));
        using var other = services.BuildServiceProvider();
        var quota = other.GetRequiredKeyedService<IPartitionedRateLimiter<Write>>("time");
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            quota.TryAcquireAsync(new("A"), 1, quotaCanceled.Token).AsTask());
    }

    [Fact]
    public void InvalidBranchesFailDuringConfiguration() {
        Assert.Throws<ArgumentNullException>(() => Create(p => p.When(null!, b => b.MaxConcurrency(1))));
        Assert.Throws<ArgumentNullException>(() => Create(p => p.When(_ => false, null!)));
        Assert.Throws<InvalidOperationException>(() => Create(p => p.When(_ => false, _ => { })));
        var rate = new ServiceCollection().AddWiaojRateLimiting();
        Assert.Throws<InvalidOperationException>(() => rate.AddKeyedPartitionedPolicy<Write>("empty", p => p.When(_ => false, _ => { })));
    }
}
