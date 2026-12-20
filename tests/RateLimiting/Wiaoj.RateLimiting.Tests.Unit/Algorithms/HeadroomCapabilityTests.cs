using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.Testing;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

/// <summary>
/// Pins the support matrix documented in the RateLimiting README: an algorithm either exposes
/// <see cref="IRateLimitHeadroom"/> or is deliberately marked unsupported.
/// </summary>
[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "Headroom")]
public sealed class HeadroomCapabilityTests {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private sealed record Request(string Tenant);

    [Fact]
    public void SupportedAlgorithms_ExposeHeadroom() {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        DistributedCounterTestContext counters = new(clock);

        Assert.IsAssignableFrom<IRateLimitHeadroom>(new TokenBucketRateLimiter(4, Window, clock));
        Assert.IsAssignableFrom<IRateLimitHeadroom>(
            new SlidingWindowRateLimiter(counters.Factory, "capability", 4, Window, clock));
        Assert.IsAssignableFrom<IRateLimitHeadroom>(new SlidingWindowLogRateLimiter(4, Window, clock));
        Assert.IsAssignableFrom<IRateLimitHeadroom>(
            new GcraRateLimiter(counters.Factory, "capability", 4, Window, clock));
    }

    [Fact]
    public void UnsupportedAlgorithms_AreDeliberatelyMarked() {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        DistributedCounterTestContext counters = new(clock);

        Assert.IsNotAssignableFrom<IRateLimitHeadroom>(
            new FixedWindowRateLimiter(counters.Factory, 4, Window));
        Assert.IsNotAssignableFrom<IRateLimitHeadroom>(
            new LeakyBucketQueueRateLimiter(4, Window, clock));
        Assert.IsNotAssignableFrom<IRateLimitHeadroom>(
            new CompositeRateLimiter(new TokenBucketRateLimiter(4, Window, clock), new SlidingWindowLogRateLimiter(4, Window, clock)));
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
