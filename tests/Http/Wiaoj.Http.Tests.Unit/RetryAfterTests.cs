using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;

namespace Wiaoj.Http.Tests.Unit;

public sealed class RetryAfterTests {
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Diagnostic_read_distinguishes_absence_empty_malformed_range_and_limits() {
        using var response = new HttpResponseMessage();
        Assert.True(RetryAfter.Read(response.Headers) is HttpAbsent);
        Assert.True(RetryAfter.Read((string?)null) is HttpAbsent);
        Assert.True(RetryAfter.Read("") is HttpInvalid);
        Assert.True(RetryAfter.Read("bad") is HttpInvalid);
        Assert.True(RetryAfter.Read("2147483648") is HttpUnsupported);
        Assert.True(RetryAfter.Read("60", limits: new(1, 1)) is HttpLimitExceeded);
        Assert.True(RetryAfter.Read("0") is HttpSuccess<TimeSpan> { Value: var delay } && delay == TimeSpan.Zero);
        response.Headers.TryAddWithoutValidation("Retry-After", ["1", "2"]);
        Assert.True(RetryAfter.Read(response.Headers) is HttpInvalid);
        Assert.True(RetryAfter.Read(response.Headers, limits: new(100, 1)) is HttpLimitExceeded);
    }

    [Fact]
    public void Diagnostic_date_read_clamps_elapsed_date_while_nullable_convenience_preserves_its_contract() {
        using var response = new HttpResponseMessage();
        response.Headers.RetryAfter = new(Now.AddSeconds(-1));
        Assert.Equal(TimeSpan.Zero, RetryAfter.Read(response.Headers, new ControlledClock()).Value);
        Assert.Null(RetryAfter.GetDelay(response.Headers, new ControlledClock()));
    }

    [Theory]
    [InlineData("\u00a060")]
    [InlineData("60\u00a0")]
    [InlineData("\u00a02147483648\u00a0")]
    [InlineData("\r\n60\r\n")]
    [InlineData("\r2147483648\n")]
    [InlineData("\u200360\u2003")]
    public void Diagnostic_numeric_range_fallback_does_not_treat_non_http_whitespace_as_valid_syntax(string header) {
        Assert.True(RetryAfter.Read(header) is HttpInvalid);
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData(" \t2147483648\t ")]
    public void Diagnostic_numeric_range_fallback_allows_only_http_optional_whitespace(string header) {
        Assert.True(RetryAfter.Read(header) is HttpUnsupported);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Typed_delta_and_date_preserve_fractional_precision_without_warmed_allocations(bool date) {
        var clock = new ControlledClock { Utc = Now.AddTicks(7654321) };
        var expected = TimeSpan.FromTicks(12345678);
        using var response = new HttpResponseMessage();
        response.Headers.RetryAfter = date ? new(clock.Utc + expected) : new(expected);
        Assert.Equal(expected, RetryAfter.GetDelay(response.Headers, clock));

        for(int i = 0; i < 10; i++) MeasureTypedDelay(response.Headers, clock, out _);
        long allocated = MeasureTypedDelay(response.Headers, clock, out long sum);
        Assert.Equal(expected.Ticks * 10000, sum);
        Assert.Equal(0, allocated);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureTypedDelay(HttpResponseHeaders headers, TimeProvider clock, out long sum) {
        long before = GC.GetAllocatedBytesForCurrentThread();
        sum = 0;
        for(int i = 0; i < 10000; i++) sum += RetryAfter.GetDelay(headers, clock)?.Ticks ?? -1;
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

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
