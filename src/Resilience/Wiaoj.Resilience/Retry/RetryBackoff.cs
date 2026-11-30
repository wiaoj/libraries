using Wiaoj.Extensions;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience;

/// <summary>
/// Provides shared backoff and jitter delay calculations for retry strategies.
/// </summary>
public static class RetryBackoff {
    /// <summary>
    /// Calculates the delay before the specified 1-based retry attempt.
    /// </summary>
    /// <param name="baseDelay">The base delay before applying a backoff curve.</param>
    /// <param name="maxDelay">The upper bound on a computed retry delay.</param>
    /// <param name="backoffType">The backoff curve to apply.</param>
    /// <param name="jitter">The jitter ratio; zero disables randomization.</param>
    /// <param name="retryAttempt">The 1-based retry attempt number.</param>
    /// <returns>The computed delay, bounded by the maximum delay.</returns>
    public static TimeSpan CalculateDelay(
        TimeSpan baseDelay,
        TimeSpan maxDelay,
        RetryBackoffType backoffType,
        Percentage jitter,
        int retryAttempt) {
        Preca.ThrowIfNegative(baseDelay);
        Preca.ThrowIfNegative(maxDelay);
        Preca.ThrowIfLessThan(retryAttempt, 1);

        if(baseDelay <= TimeSpan.Zero) {
            return TimeSpan.Zero;
        }

        double baseMs = baseDelay.TotalMilliseconds;
        double maxMs = maxDelay.TotalMilliseconds;

        double delayMs = backoffType switch {
            RetryBackoffType.Constant => baseMs,
            RetryBackoffType.Linear => baseMs * retryAttempt,
            RetryBackoffType.Exponential => baseMs * Math.Pow(2, retryAttempt - 1),
            _ => baseMs
        };

        TimeSpan delay = double.IsInfinity(delayMs) || double.IsNaN(delayMs) || delayMs >= maxMs
            ? maxDelay
            : TimeSpan.FromMilliseconds(delayMs);

        if(!jitter.IsZero) {
            delay = delay.WithJitter(jitter);

            if(delay > maxDelay) {
                TimeSpan excess = delay - maxDelay;
                delay = maxDelay - excess;
            }

            if(delay < TimeSpan.Zero) {
                delay = TimeSpan.Zero;
            }
        }

        return delay;
    }
}