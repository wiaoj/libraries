using Wiaoj.Http;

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
        if(!options.RespectRetryAfterHeader || RetryAfter.GetDelay(response.Headers, timeProvider) is not { } serverDelay) {
            return true;
        }

        if(serverDelay > options.MaxDelay) {
            return false;
        }

        if(serverDelay > delay) {
            delay = serverDelay;
        }

        return true;
    }
}
