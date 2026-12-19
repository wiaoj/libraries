using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Testing;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "Gcra")]
public sealed class GcraHeadroomTests {
    private static (GcraRateLimiter Limiter, FakeTimeProvider Time) Create(int limit = 10) {
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        DistributedCounterTestContext context = new(time);
        return (new GcraRateLimiter(context.Factory, "headroom", limit, TimeSpan.FromMinutes(1), time), time);
    }

    [Fact]
    public async Task AFreshKey_HasTheWholeLimit() {
        (GcraRateLimiter limiter, _) = Create();

        RateLimitHeadroom headroom = await limiter.PeekAsync("fresh", TestContext.Current.CancellationToken);

        Assert.Equal(new RateLimitHeadroom(10, 10, TimeSpan.Zero), headroom);
    }

    [Fact]
    public async Task Peeking_SpendsNothing_HoweverOften() {
        (GcraRateLimiter limiter, _) = Create(limit: 3);
        CancellationToken ct = TestContext.Current.CancellationToken;

        await limiter.TryAcquireAsync("k", 2, ct);
        for(int i = 0; i < 5; i++) {
            Assert.Equal(1, (await limiter.PeekAsync("k", ct)).Remaining);
        }

        RateLimitDecision last = await limiter.TryAcquireAsync("k", 1, ct);
        Assert.True(last.IsAllowed);
    }

    [Fact]
    public async Task RemainingAndResetAfterFollowTheStoredTat() {
        (GcraRateLimiter limiter, FakeTimeProvider time) = Create(limit: 4);
        CancellationToken ct = TestContext.Current.CancellationToken;
        // 60s period over 4 permits -> 15s emission interval; one unit pushes the TAT 15s ahead.
        await limiter.TryAcquireAsync("k", 1, ct);

        RateLimitHeadroom headroom = await limiter.PeekAsync("k", ct);

        Assert.Equal(3, headroom.Remaining);
        Assert.Equal(TimeSpan.FromSeconds(15), headroom.ResetAfter);

        time.Advance(TimeSpan.FromSeconds(15));
        RateLimitHeadroom later = await limiter.PeekAsync("k", ct);
        Assert.Equal(4, later.Remaining);
        Assert.Equal(TimeSpan.Zero, later.ResetAfter);
    }

    [Fact]
    public async Task AnExhaustedKey_ReadsZero_NeverBelow() {
        (GcraRateLimiter limiter, _) = Create(limit: 2);
        CancellationToken ct = TestContext.Current.CancellationToken;

        await limiter.TryAcquireAsync("x", 2, ct);

        Assert.Equal(0, (await limiter.PeekAsync("x", ct)).Remaining);
    }
}
