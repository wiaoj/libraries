using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "PartitionedStateBounds")]
public sealed class PartitionedStateBoundsTests(ITestOutputHelper output) {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private sealed record Request(string Tenant, int User = 1, int Device = 1);

    private static ServiceProvider Create(Action<IPartitionedRateLimitPolicyBuilder<Request>> configure, FakeTimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting().AddPartitionedPolicy(configure);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static PartitionedRateLimiter<Request> Resolve(IServiceProvider provider) =>
        Assert.IsType<PartitionedRateLimiter<Request>>(provider.GetRequiredService<IPartitionedRateLimiter<Request>>());

    [Fact]
    public async Task HighFanoutTenantUserDevice_KeepsEveryRuleBoundedAndCleanupCostRecorded() {
        FakeTimeProvider clock = new();
        using var provider = Create(root => {
            root.UseTokenBucket(1_000_000, Window);
            root.PartitionBy(x => x.Tenant, tenant => {
                tenant.UseTokenBucket(64, Window, maxKeys: 16);
                tenant.PartitionBy(x => x.User, user => {
                    user.UseTokenBucket(32, Window, maxKeys: 64);
                    user.PartitionBy(x => x.Device).UseTokenBucket(4, Window, maxKeys: 128);
                });
            });
        }, clock);
        var limiter = Resolve(provider);
        int[] caps = [1, 16, 64, 128];

        long memoryBefore = GC.GetTotalMemory(forceFullCollection: true);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for(int i = 0; i < 4096; i++) {
            await limiter.TryAcquireAsync(new($"tenant-{i % 32}", i % 16, i % 32), 1, Ct);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        long memoryPeak = GC.GetTotalMemory(forceFullCollection: true);

        // A live path keeps its exact consumed quota while unrelated branches churn.
        Request live = new("tenant-0", 0, 0);
        RateLimitDecision before = await limiter.TryAcquireAsync(live, 1, Ct);
        for(int i = 0; i < 256; i++) await limiter.TryAcquireAsync(new($"churn-{i}", i % 16, i % 32), 1, Ct);
        RateLimitDecision after = await limiter.TryAcquireAsync(live, 1, Ct);
        Assert.Equal(before.IsAllowed, after.IsAllowed);
        Assert.Equal(before.RejectionReason, after.RejectionReason);
        Assert.Equal(before.Remaining, after.Remaining);

        Assert.InRange(limiter.RetainedEntryCount, 1, caps.Sum());

        clock.Advance(Window);
        int retained = limiter.RetainedEntryCount;
        long cleanupStarted = Stopwatch.GetTimestamp();
        int removed = limiter.PruneIdle();
        double cleanupMs = Stopwatch.GetElapsedTime(cleanupStarted).TotalMilliseconds;
        long memoryAfter = GC.GetTotalMemory(forceFullCollection: true);

        Assert.Equal(retained, removed);
        Assert.Equal(0, limiter.RetainedEntryCount);
        Assert.Equal(0, limiter.PruneIdle());
        output.WriteLine($"cap=[{string.Join(",", caps)}]");
        output.WriteLine($"retained before cleanup={retained}; removed={removed}; cleanup={cleanupMs:F3} ms; allocations={allocated} B");
        output.WriteLine($"managed memory before/peak/after={memoryBefore}/{memoryPeak}/{memoryAfter} B (process-wide, diagnostic)");
    }

    [Theory]
    [InlineData(1, 16)]
    [InlineData(2, 64)]
    [InlineData(3, 128)]
    public async Task EachPartitionRuleRejectsAtItsKeyCap(int rule, int cap) {
        FakeTimeProvider clock = new();
        using var provider = Create(root => {
            root.UseTokenBucket(1_000_000, Window);
            root.PartitionBy(x => x.Tenant, tenant => {
                if(rule == 1) tenant.UseTokenBucket(1_000_000, Window, maxKeys: cap);
                else tenant.UseTokenBucket(1_000_000, Window);
                tenant.PartitionBy(x => x.User, user => {
                    if(rule == 2) user.UseTokenBucket(1_000_000, Window, maxKeys: cap);
                    else user.UseTokenBucket(1_000_000, Window);
                    user.PartitionBy(x => x.Device)
                        .UseTokenBucket(1_000_000, Window, maxKeys: rule == 3 ? cap : 4096);
                });
            });
        }, clock);
        var limiter = Resolve(provider);

        for(int index = 0; index < cap; index++) {
            Request request = rule switch {
                1 => new($"tenant-{index}"),
                2 => new("tenant", index),
                3 => new("tenant", 0, index),
                _ => throw new ArgumentOutOfRangeException(nameof(rule))
            };
            Assert.True((await limiter.TryAcquireAsync(request, 1, Ct)).IsAllowed, $"rule {rule}, key {index}");
        }

        Request overflow = rule switch {
            1 => new("tenant-overflow"),
            2 => new("tenant", cap),
            3 => new("tenant", 0, cap),
            _ => throw new ArgumentOutOfRangeException(nameof(rule))
        };
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached,
            (await limiter.TryAcquireAsync(overflow, 1, Ct)).RejectionReason);
    }

    [Fact]
    public async Task ConcurrentExpiryAndReacquisition_KeepsRetainedKeysBoundedAndLiveQuotaUnchanged() {
        FakeTimeProvider clock = new();
        using var provider = Create(root => {
            root.PartitionBy(x => x.Tenant, tenant => {
                tenant.UseTokenBucket(100, Window, maxKeys: 4);
                tenant.PartitionBy(x => x.User).UseTokenBucket(1, Window, maxKeys: 4);
            });
        }, clock);
        var limiter = Resolve(provider);
        Request live = new("tenant-live", 1);

        for(int round = 0; round < 50; round++) {
            clock.Advance(Window);
            Assert.True((await limiter.TryAcquireAsync(live, 1, Ct)).IsAllowed);
            Assert.False((await limiter.TryAcquireAsync(live, 1, Ct)).IsAllowed);

            int allowed = 0;
            await Parallel.ForAsync(0, 64, Ct, async (i, ct) => {
                if(i % 2 == 0) {
                    limiter.PruneIdle();
                }
                else if((await limiter.TryAcquireAsync(i % 4 == 1 ? live : new($"tenant-{round % 4}", i % 4), 1, ct)).IsAllowed) {
                    Interlocked.Increment(ref allowed);
                }
            });

            // The exact count depends on which distinct fresh user buckets the 32 parallel
            // calls reach; at least one fresh bucket always admits, and the bound stays below
            // the tracked-entry cap. It is a range on purpose, not a deterministic value.
            Assert.InRange(allowed, 1, 8);
            Assert.InRange(limiter.RetainedEntryCount, 0, 8);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded,
                (await limiter.TryAcquireAsync(live, 1, Ct)).RejectionReason);
        }

        clock.Advance(Window);
        Assert.True(limiter.PruneIdle() > 0);
        Assert.Equal(0, limiter.RetainedEntryCount);
    }

    [Fact]
    public async Task DeniedDescendant_LeavesNoOrphanAncestorAfterItsWindow() {
        FakeTimeProvider clock = new();
        using var provider = Create(root => root.PartitionBy(x => x.Tenant, tenant => {
            tenant.UseTokenBucket(100, Window, maxKeys: 1);
            tenant.PartitionBy(x => x.User).UseTokenBucket(1, Window, maxKeys: 1);
        }), clock);
        var limiter = Resolve(provider);

        Assert.True((await limiter.TryAcquireAsync(new("A", 1), 1, Ct)).IsAllowed);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached,
            (await limiter.TryAcquireAsync(new("A", 2), 1, Ct)).RejectionReason);
        Assert.Equal(RateLimitRejectionReason.PartitionLimitReached,
            (await limiter.TryAcquireAsync(new("B", 3), 1, Ct)).RejectionReason);
        // The charged ancestors keep their live quota; no descendant was admitted after the denial.
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded,
            (await limiter.TryAcquireAsync(new("A", 1), 1, Ct)).RejectionReason);

        clock.Advance(Window);
        Assert.Equal(2, limiter.PruneIdle());
        Assert.Equal(0, limiter.RetainedEntryCount);
    }

    [Fact]
    public async Task PruningAnAncestor_DoesNotEvictAnUnexpiredChildQuota() {
        FakeTimeProvider clock = new();
        using var provider = Create(root => root.PartitionBy(x => x.Tenant, tenant => {
            tenant.UseTokenBucket(100, Window, maxKeys: 1);
            tenant.PartitionBy(x => x.User).UseTokenBucket(1, Window * 5, maxKeys: 1);
        }), clock);
        var limiter = Resolve(provider);

        Assert.True((await limiter.TryAcquireAsync(new("A", 1), 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync(new("A", 1), 1, Ct)).IsAllowed);
        clock.Advance(Window);

        Assert.Equal(1, limiter.PruneIdle());

        RateLimitDecision decision = await limiter.TryAcquireAsync(new("A", 1), 1, Ct);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, decision.RejectionReason);
        Assert.Equal(0, decision.Remaining);
    }
}
