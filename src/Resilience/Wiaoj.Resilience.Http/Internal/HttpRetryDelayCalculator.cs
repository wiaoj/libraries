using System.Net.Http.Headers;

namespace Wiaoj.Resilience.Http.Internal;

internal static class HttpRetryDelayCalculator {
    public static TimeSpan CalculateBackoff(HttpRetryOptions options, int retryAttempt) =>
        RetryBackoff.CalculateDelay(options.Delay, options.MaxDelay, options.BackoffType, options.Jitter, retryAttempt);

    public static bool TryCalculateResponseDelay(
        HttpRetryOptions options,
        int retryAttempt,
        HttpResponseMessage response,
        TimeProvider timeProvider,
        out TimeSpan delay) {
        delay = CalculateBackoff(options, retryAttempt);
        if(!options.RespectRetryAfterHeader || response.Headers.RetryAfter is not RetryConditionHeaderValue header) {
            return true;
        }

        TimeSpan? serverDelay = header.Delta ?? (header.Date - timeProvider.GetUtcNow());
        if(serverDelay > options.MaxDelay) {
            return false;
        }

        if(serverDelay is { } minimumDelay && minimumDelay > delay) {
            delay = minimumDelay;
        }

        return true;
    }
}
