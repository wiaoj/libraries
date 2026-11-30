using Wiaoj.Extensions;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience.Tests.Unit.Retry;

public sealed class RetryDelayCalculatorTests {
    [Fact]
    public void Calculate_Constant_ShouldAlwaysReturnBaseDelay() {
        RetryOptions options = new() {
            Delay = TimeSpan.FromSeconds(2),
            MaxDelay = TimeSpan.FromSeconds(10),
            BackoffType = RetryBackoffType.Constant,
            Jitter = Percentage.Zero
        };

        Assert.Equal(TimeSpan.FromSeconds(2), RetryDelayCalculator.Calculate(options, 1));
        Assert.Equal(TimeSpan.FromSeconds(2), RetryDelayCalculator.Calculate(options, 2));
        Assert.Equal(TimeSpan.FromSeconds(2), RetryDelayCalculator.Calculate(options, 3));
    }

    [Fact]
    public void Calculate_Linear_ShouldScaleAndCapAtMaxDelay() {
        RetryOptions options = new() {
            Delay = TimeSpan.FromSeconds(2),
            MaxDelay = TimeSpan.FromSeconds(5),
            BackoffType = RetryBackoffType.Linear,
            Jitter = Percentage.Zero
        };

        Assert.Equal(TimeSpan.FromSeconds(2), RetryDelayCalculator.Calculate(options, 1));
        Assert.Equal(TimeSpan.FromSeconds(4), RetryDelayCalculator.Calculate(options, 2));
        Assert.Equal(TimeSpan.FromSeconds(5), RetryDelayCalculator.Calculate(options, 3));
    }

    [Fact]
    public void Calculate_Exponential_ShouldDoubleAndCapAtMaxDelay() {
        RetryOptions options = new() {
            Delay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(5),
            BackoffType = RetryBackoffType.Exponential,
            Jitter = Percentage.Zero
        };

        Assert.Equal(TimeSpan.FromSeconds(1), RetryDelayCalculator.Calculate(options, 1));
        Assert.Equal(TimeSpan.FromSeconds(2), RetryDelayCalculator.Calculate(options, 2));
        Assert.Equal(TimeSpan.FromSeconds(4), RetryDelayCalculator.Calculate(options, 3));
        Assert.Equal(TimeSpan.FromSeconds(5), RetryDelayCalculator.Calculate(options, 4));
    }

    [Fact]
    public void Calculate_ExtremeAttemptNumber_ShouldNotOverflow() {
        RetryOptions options = new() {
            Delay = TimeSpan.FromSeconds(1),
            MaxDelay = TimeSpan.FromSeconds(30),
            BackoffType = RetryBackoffType.Exponential,
            Jitter = Percentage.Zero
        };

        TimeSpan delay = RetryDelayCalculator.Calculate(options, 1000);

        Assert.Equal(TimeSpan.FromSeconds(30), delay);
    }

    [Fact]
    public void Calculate_WithJitter_ShouldRemainWithinZeroAndMaxDelay() {
        RetryOptions options = new() {
            Delay = TimeSpan.FromSeconds(10),
            MaxDelay = TimeSpan.FromSeconds(10),
            BackoffType = RetryBackoffType.Constant,
            Jitter = Jitter.VeryLarge
        };

        for(int i = 0; i < 100; i++) {
            TimeSpan delay = RetryDelayCalculator.Calculate(options, 1);
            Assert.InRange(delay, TimeSpan.Zero, options.MaxDelay);
        }
    }
}