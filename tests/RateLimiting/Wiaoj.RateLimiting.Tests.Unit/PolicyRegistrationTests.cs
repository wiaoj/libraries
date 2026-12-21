using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Wiaoj.DistributedCounter;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "PolicyRegistration")]
public sealed class PolicyRegistrationTests {
    private sealed record Upload(string Tenant);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task RequestMetrics_UseAutomaticLabelsAndNeverPartitionValues() {
        var events = new ConcurrentBag<(string Instrument, string Policy, string Type)>();
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting") source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => {
            string policy = "", type = "";
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy") policy = (string)tag.Value!;
                if(tag.Key == "rate_limit.request_type") type = (string)tag.Value!;
            }
            if(type.Contains(nameof(PolicyRegistrationTests), StringComparison.Ordinal))
                events.Add((instrument.Name, policy, type));
        });
        listener.Start();
        ServiceCollection services = new();
        var rate = services.AddWiaojRateLimiting();
        FakeCounterStorage storage = new(new FakeTimeProvider());
        rate.ConfigureCounters(c => c.Services.AddSingleton<ICounterStorage>(storage));
        var root = rate.AddPolicy<Upload>();
        // The root stays local so the injected bounded-store failure reaches only the two classified windows.
        root.UseTokenBucket(10, Minute);
        root.PartitionBy(x => x.Tenant).UseTokenBucket(10, Minute);
        root.When(_ => true, child => child.UseSlidingWindow(10, Minute)
            .OnStoreFailure(StoreFailureBehavior.FailOpen, ex => ex is TimeoutException));
        root.When(_ => true, child => child.UseSlidingWindow(10, Minute)
            .OnStoreFailure(StoreFailureBehavior.FailClosed, ex => ex is TimeoutException));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
        var first = await limiter.TryAcquireAsync(new("secret-partition"), 1, Ct);
        Assert.True(first.TryGetValue(out IConcurrencyPermit? permit));
        permit.Dispose();
        storage.SimulateTryIncrementFailure(new TimeoutException());
        var second = await limiter.TryAcquireAsync(new("secret-partition"), 1, Ct);
        Assert.True(second.TryGetValue(out RateLimitRejection denial));
        Assert.Equal(RateLimitRejectionReason.StoreUnavailable, denial.Reason);
        Assert.Equal(6, events.Count(e => e.Instrument == "rate_limit.decisions"));
        Assert.Equal(6, events.Count(e => e.Instrument == "rate_limit.cost.consumed"));
        Assert.Single(events, e => e.Instrument == "rate_limit.store.fail_open");
        Assert.Single(events, e => e.Instrument == "rate_limit.store.fail_closed");
        Assert.All(events, e => {
            Assert.Equal("Upload", e.Policy);
            Assert.DoesNotContain("secret-partition", e.Type);
            Assert.Contains("Upload", e.Type);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UsePolicy_ResolvesReusableRuleRegardlessOfRegistrationOrder(bool registerNamedFirst) {
        ServiceCollection services = new();
        var rate = services.AddWiaojRateLimiting();
        const string policyName = "uploads";
        if(registerNamedFirst) rate.AddPolicy(policyName, p => p.UseTokenBucket(1, Minute));
        rate.AddPolicy<Upload>(p => p.UsePolicy(policyName));
        if(!registerNamedFirst) rate.AddPolicy(policyName, p => p.UseTokenBucket(1, Minute));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRequestLimiter<Upload>>();
        Upload input = new("A");
        var first = await limiter.TryAcquireAsync(input, 1, Ct);
        Assert.True(first.TryGetValue(out IConcurrencyPermit? permit));
        permit.Dispose();
        var second = await limiter.TryAcquireAsync(input, 1, Ct);
        Assert.True(second.TryGetValue(out RateLimitRejection refusal));
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, refusal.Reason);
    }

    [Fact]
    public void UsePolicy_ThrowsWhenRuleIsMissing() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddPolicy<Upload>(p => p.UsePolicy("absent"));
        using var provider = services.BuildServiceProvider();
        Assert.Throws<KeyNotFoundException>(() => provider.GetRequiredService<IRequestLimiter<Upload>>());
    }

    [Fact]
    public async Task StandaloneRegistrations_AreIndependentUnkeyedSingletons() {
        ServiceCollection services = new();
        var rate = services.AddWiaojRateLimiting();
        rate.AddConcurrencyPolicy<Upload>().MaxConcurrency(1);
        rate.AddPartitionedPolicy<Upload>(p => p.UseTokenBucket(1, Minute));
        Assert.Throws<InvalidOperationException>(() => rate.AddConcurrencyPolicy<Upload>(p => p.MaxConcurrency(2)));
        Assert.Throws<InvalidOperationException>(() => rate.AddPartitionedPolicy<Upload>((_, p) => p.UseTokenBucket(2, Minute)));
        using var provider = services.BuildServiceProvider();
        var slots = provider.GetRequiredService<IConcurrencyLimiter<Upload>>();
        var quota = provider.GetRequiredService<IPartitionedRateLimiter<Upload>>();
        Assert.Same(slots, provider.GetRequiredService<IConcurrencyLimiter<Upload>>());
        Assert.Same(quota, provider.GetRequiredService<IPartitionedRateLimiter<Upload>>());
        Upload request = new("A");
        Assert.True(slots.TryAcquire(request, Ct).TryGetValue(out IConcurrencyPermit? slot));
        using(slot) {
            Assert.True((await quota.TryAcquireAsync(request, 1, Ct)).IsAllowed);
            Assert.False((await quota.TryAcquireAsync(request, 1, Ct)).IsAllowed);
        }
    }

    [Fact]
    public async Task DefaultPartitionMetrics_KeepGenericTypesReadable() {
        ServiceCollection services = new();
        services.AddWiaojRateLimiting().AddPartitionedPolicy<List<Upload>>((_, root) =>
            root.PartitionBy(x => x[0].Tenant).UseTokenBucket(1, Minute, maxKeys: 1));
        using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IPartitionedRateLimiter<List<Upload>>>();
        var events = new ConcurrentBag<string>();
        using MeterListener listener = new();
        listener.InstrumentPublished = (instrument, source) => {
            if(instrument.Meter.Name == "Wiaoj.RateLimiting") source.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => {
            string? label = null, type = null;
            foreach(var tag in tags) {
                if(tag.Key == "rate_limit.policy") label = tag.Value as string;
                if(tag.Key == "rate_limit.request_type") type = tag.Value as string;
            }
            if(label == "List<Upload>" && type?.Contains(nameof(PolicyRegistrationTests), StringComparison.Ordinal) == true)
                events.Add(instrument.Name);
        });
        listener.Start();
        Assert.True((await limiter.TryAcquireAsync([new("first")], 1, Ct)).IsAllowed);
        Assert.False((await limiter.TryAcquireAsync([new("second")], 1, Ct)).IsAllowed);
        Assert.Contains("rate_limit.partition.events", events);
        Assert.Contains("rate_limit.decisions", events);
    }
}
