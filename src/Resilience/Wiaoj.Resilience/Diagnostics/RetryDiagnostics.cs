using Microsoft.Extensions.Logging;

namespace Wiaoj.Resilience.Diagnostics;

internal static class RetryDiagnostics {
    public static void RecordExceptionAttempt(ILogger logger, RetryAttemptContext context, Exception exception) {
        RetryMetrics.RecordAttempt(context.Key, context.AttemptNumber);
        logger.LogRetryExceptionAttempt(
            context.Key,
            context.AttemptNumber,
            context.MaxRetryAttempts,
            context.Delay.TotalMilliseconds,
            exception);
    }

    public static void RecordResultAttempt(ILogger logger, RetryAttemptContext context) {
        RetryMetrics.RecordAttempt(context.Key, context.AttemptNumber);
        logger.LogRetryResultAttempt(
            context.Key,
            context.AttemptNumber,
            context.MaxRetryAttempts,
            context.Delay.TotalMilliseconds);
    }

    public static void RecordRecovered(ILogger logger, string key, int attempts) {
        RetryMetrics.RecordRecovered(key, attempts);
        logger.LogRetryRecovered(key, attempts);
    }

    public static void RecordExceptionExhausted(ILogger logger, string key, int attempts, Exception exception) {
        RetryMetrics.RecordExhausted(key, attempts);
        logger.LogRetryExceptionExhausted(key, attempts, exception);
    }

    public static void RecordResultExhausted(ILogger logger, string key, int attempts) {
        RetryMetrics.RecordExhausted(key, attempts);
        logger.LogRetryResultExhausted(key, attempts);
    }
}