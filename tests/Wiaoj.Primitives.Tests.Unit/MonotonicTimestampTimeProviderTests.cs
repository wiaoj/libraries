using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Primitives.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Component", "MonotonicTimestamp")]
public sealed class MonotonicTimestampTimeProviderTests {
    private sealed class ManualTimeProvider(long timestamp, long frequency) : TimeProvider {
        public long Timestamp { get; set; } = timestamp;
        public override long GetTimestamp() => Timestamp;
        public override long TimestampFrequency => frequency;
    }

    [Theory]
    [InlineData(long.MaxValue - 10, 1)]
    [InlineData(long.MinValue, 1)]
    public void LargeOrigin_ShouldNotOverflow_AndShouldPreserveElapsedTime(long origin, long frequency) {
        // A 1 Hz counter overflows absolute scaling on Windows as well as Linux.
        ManualTimeProvider provider = new(origin, frequency);
        MonotonicTimestamp start = provider.GetMonotonicTimestamp();
        provider.Timestamp += 2;
        MonotonicTimestamp end = provider.GetMonotonicTimestamp();

        Assert.Equal(0, start.RawTicks);
        Assert.Equal(TimeSpan.FromSeconds(2), end - start);
        Assert.Equal(start + TimeSpan.FromSeconds(2), end);
        Assert.Equal(TimeSpan.FromSeconds(2), start.ElapsedSince(provider));
    }

    [Fact]
    public void MatchingFrequency_ShouldAlsoUseProviderRelativeOrigin() {
        ManualTimeProvider provider = new(long.MaxValue - Stopwatch.Frequency, Stopwatch.Frequency);
        MonotonicTimestamp start = provider.GetMonotonicTimestamp();
        provider.Timestamp += Stopwatch.Frequency;

        Assert.Equal(0, start.RawTicks);
        Assert.Equal(TimeSpan.FromSeconds(1), provider.GetMonotonicTimestamp() - start);
    }

    [Fact]
    public void ElapsedSince_ShouldUseNormalizedTicks() {
        ManualTimeProvider provider = new(100, 3);
        MonotonicTimestamp start = provider.GetMonotonicTimestamp();
        provider.Timestamp += 6;

        Assert.Equal(TimeSpan.FromSeconds(2), start.ElapsedSince(provider));
        Assert.Equal(start.TimePassed(provider), start.ElapsedSince(provider));
    }

    [Fact]
    public void FakeTimeProvider_ShouldPreserveElapsedTimeAndDeadlines() {
        FakeTimeProvider provider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        MonotonicTimestamp start = provider.GetMonotonicTimestamp();
        MonotonicTimestamp deadline = start + TimeSpan.FromSeconds(5);
        provider.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(TimeSpan.FromSeconds(2), start.ElapsedSince(provider));
        Assert.Equal(TimeSpan.FromSeconds(3), deadline.TimeUntil(provider));
        Assert.Equal(TimeSpan.FromSeconds(2), start.TimePassed(provider));
        Assert.True(start - TimeSpan.FromSeconds(1) < start);
    }

    [Fact]
    public void Providers_ShouldKeepIndependentStableOrigins() {
        ManualTimeProvider first = new(long.MaxValue - 10, 1);
        ManualTimeProvider second = new(long.MinValue, 1);
        MonotonicTimestamp firstStart = MonotonicTimestamp.From(first);
        MonotonicTimestamp secondStart = MonotonicTimestamp.From(second);
        first.Timestamp += 3;
        second.Timestamp += 7;

        Assert.Equal(TimeSpan.FromSeconds(3), MonotonicTimestamp.From(first) - firstStart);
        Assert.Equal(TimeSpan.FromSeconds(7), MonotonicTimestamp.From(second) - secondStart);
        Assert.Equal(MonotonicTimestamp.From(first), MonotonicTimestamp.From(first));
    }

    [Fact]
    public void WideCounterDifference_ShouldBeScaledBeforeNarrowing() {
        ManualTimeProvider provider = new(long.MinValue, long.MaxValue);
        MonotonicTimestamp start = MonotonicTimestamp.From(provider);
        provider.Timestamp = long.MaxValue;

        Assert.Equal(TimeSpan.FromSeconds(2), MonotonicTimestamp.From(provider) - start);
    }

    [Fact]
    public void ConcurrentFirstUse_ShouldShareOneOrigin() {
        for(int iteration = 0; iteration < 50; iteration++) {
            ManualTimeProvider provider = new(long.MaxValue - 10, 1);
            MonotonicTimestamp[] timestamps = new MonotonicTimestamp[64];
            Parallel.For(0, timestamps.Length, index => timestamps[index] = MonotonicTimestamp.From(provider));

            Assert.All(timestamps, timestamp => Assert.Equal(0, timestamp.RawTicks));
            provider.Timestamp += 2;
            Assert.All(timestamps, timestamp => Assert.Equal(TimeSpan.FromSeconds(2), MonotonicTimestamp.From(provider) - timestamp));
        }
    }

    [Fact]
    public void SystemProvider_ShouldRemainInStopwatchDomain() {
        long before = Stopwatch.GetTimestamp();
        MonotonicTimestamp timestamp = MonotonicTimestamp.From(TimeProvider.System);
        long after = Stopwatch.GetTimestamp();

        Assert.InRange(timestamp.RawTicks, before, after);
    }
}
