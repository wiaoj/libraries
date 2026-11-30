namespace Wiaoj.Resilience.Internal;

internal static class RetryDelayCalculator {
    public static TimeSpan Calculate(RetryOptions options, int retryAttempt) {
        return RetryBackoff.CalculateDelay(
            options.Delay,
            options.MaxDelay,
            options.BackoffType,
            options.Jitter,
            retryAttempt);
    }
}