namespace Wiaoj.RateLimiting.Tests.Unit.Abstractions;

[Trait("Category", "Unit")]
[Trait("Component", "Abstractions")]
[Trait("Feature", "Headroom")]
public sealed class RateLimitHeadroomTests {
    [Theory]
    [InlineData(10, 11, 10)]
    [InlineData(10, 10, 10)]
    [InlineData(10, 4, 4)]
    [InlineData(10, -1, 0)]
    [InlineData(1, long.MaxValue, 1)]
    public void Of_ClampsRemainingToTheConfiguredLimit(long limit, long remaining, long expected) {
        RateLimitHeadroom headroom = RateLimitHeadroom.Of(limit, remaining, TimeSpan.FromSeconds(2));

        Assert.Equal(new RateLimitHeadroom(limit, expected, TimeSpan.FromSeconds(2)), headroom);
    }

    [Fact]
    public void Of_RejectsNonPositiveLimitAndNegativeReset() {
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitHeadroom.Of(0, 0, TimeSpan.Zero));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitHeadroom.Of(-1, 0, TimeSpan.Zero));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() => RateLimitHeadroom.Of(1, 1, TimeSpan.FromTicks(-1)));
    }
}
