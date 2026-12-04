using System.Globalization;
using System.Net.Http;

namespace Wiaoj.Http.Tests.Unit;

public sealed class RetryAfterTests {
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null, null)]
    [InlineData("nonsense", null)]
    [InlineData("2147483648", null)]
    [InlineData("-1", null)]
    [InlineData("0", 0)]
    [InlineData("60", 60)]
    [InlineData("2147483647", int.MaxValue)]
    public void InterpretsTypedDeltaSeconds(string? header, int? seconds) {
        using var response = new HttpResponseMessage();
        if(header is not null) {
            Assert.True(response.Headers.TryAddWithoutValidation("Retry-After", header));
        }

        TimeSpan? expected = seconds is { } value ? TimeSpan.FromSeconds(value) : null;
        Assert.Equal(expected, RetryAfter.GetDelay(response.Headers, new ControlledClock()));
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(20, 20)]
    public void ResolvesDateAgainstSuppliedUtc(int offset, int? remaining) {
        using var response = new HttpResponseMessage();
        Assert.True(response.Headers.TryAddWithoutValidation("Retry-After", Now.AddSeconds(offset).ToString("R", CultureInfo.InvariantCulture)));
        TimeSpan? expected = remaining is { } value ? TimeSpan.FromSeconds(value) : null;
        Assert.Equal(expected, RetryAfter.GetDelay(response.Headers, new ControlledClock()));
    }

    [Fact]
    public void CountdownIgnoresUtcJumpsAndStopsAtZero() {
        var clock = new ControlledClock();
        using var response = new HttpResponseMessage();
        response.Headers.RetryAfter = new(Now.AddSeconds(20));
        var countdown = Assert.IsType<RetryAfterCountdown>(RetryAfter.Capture(response.Headers, clock));

        Assert.Equal(TimeSpan.FromSeconds(20), countdown.InitialDelay);
        clock.Utc = Now.AddHours(2);
        clock.Timestamp += TimeSpan.FromSeconds(7).Ticks;
        Assert.Equal(TimeSpan.FromSeconds(13), countdown.GetRemainingDelay());
        Assert.Null(RetryAfter.GetDelay(response.Headers, clock));
        clock.Utc = Now.AddHours(-3);
        clock.Timestamp += TimeSpan.FromSeconds(13).Ticks;
        Assert.Equal(TimeSpan.Zero, countdown.GetRemainingDelay());
        clock.Timestamp++;
        Assert.Equal(TimeSpan.Zero, countdown.GetRemainingDelay());
    }

    [Theory]
    [InlineData(long.MinValue, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(TimeSpan.TicksPerSecond, 1)]
    [InlineData(TimeSpan.TicksPerSecond + 1, 2)]
    [InlineData(long.MaxValue, int.MaxValue)]
    public void WritesBoundedSecondsWithoutFloatingPoint(long ticks, int seconds) =>
        Assert.Equal(seconds, RetryAfter.ToDeltaSeconds(TimeSpan.FromTicks(ticks)));

    private sealed class ControlledClock : TimeProvider {
        public DateTimeOffset Utc { get; set; } = Now;
        public long Timestamp { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => Utc;
        public override long GetTimestamp() => Timestamp;
    }
}
