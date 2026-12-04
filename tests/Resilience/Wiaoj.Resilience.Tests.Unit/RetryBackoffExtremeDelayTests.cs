using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Tests.Unit;

public sealed class RetryBackoffExtremeDelayTests {
    [Fact]
    public void Positive_retry_delay_near_maximum_does_not_collapse_to_zero() {
        for(int index = 0; index < 64; index++) {
            var delay = RetryBackoff.CalculateDelay(TimeSpan.MaxValue, TimeSpan.MaxValue,
                RetryBackoffType.Constant, Percentage.Half, retryAttempt: 1);

            Assert.InRange(delay, TimeSpan.FromTicks(long.MaxValue / 2), TimeSpan.MaxValue);
        }
    }
}
