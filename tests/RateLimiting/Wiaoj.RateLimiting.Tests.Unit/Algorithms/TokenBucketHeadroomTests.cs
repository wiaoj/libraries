using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

public sealed class TokenBucketHeadroomTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
        Assert.Equal(1, quota.RetainedEntryCount);
        Assert.Equal(new RateLimitHeadroom(2, 0, TimeSpan.FromSeconds(10)), await quota.PeekAsync("touched", Ct));
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(new RateLimitHeadroom(2, 2, TimeSpan.Zero), await quota.PeekAsync("touched", Ct));
        Assert.Equal(1, quota.RetainedEntryCount);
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
        Assert.Equal(1, quota.RetainedEntryCount);
    }
}
