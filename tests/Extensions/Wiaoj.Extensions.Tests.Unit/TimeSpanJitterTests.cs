using Wiaoj.Primitives;

namespace Wiaoj.Extensions.Tests.Unit;

public sealed class TimeSpanJitterTests {
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(long.MinValue, 0)]
    [InlineData(0, 0)]
    [InlineData(42, 42)]
    [InlineData(long.MaxValue - 1, long.MaxValue - 1)]
    public void Zero_jitter_preserves_nonnegative_ticks_and_clamps_negative_ticks(long ticks, long expected) {
        Assert.Equal(expected, TimeSpan.FromTicks(ticks).WithJitter(Percentage.Zero).Ticks);
    }

    [Theory]
    [InlineData(-1d, 9_000L)]
    [InlineData(0d, 10_000L)]
    [InlineData(1d, 11_000L)]
    public void Ordinary_jitter_retains_sampled_bounds(double sample, long expected) {
        Assert.Equal(expected, TimeSpanExtensions.ApplyJitter(TimeSpan.FromTicks(10_000), Jitter.Medium, sample).Ticks);
    }

    [Fact]
    public void Extreme_samples_are_bounded_without_wrapping() {
        Assert.Equal(TimeSpan.Zero, TimeSpanExtensions.ApplyJitter(TimeSpan.MaxValue, Percentage.Full, -1d));
        Assert.Equal(TimeSpan.MaxValue, TimeSpanExtensions.ApplyJitter(TimeSpan.MaxValue, Percentage.Full, 1d));
        Assert.Equal(TimeSpan.MaxValue, TimeSpanExtensions.ApplyJitter(TimeSpan.FromTicks(long.MaxValue - 1), Percentage.Half, 1d));
        Assert.Equal(TimeSpan.Zero, TimeSpan.MinValue.WithJitter(Percentage.Full));
    }
}
