using Microsoft.Extensions.Logging;

namespace Wiaoj.Resilience.Http.Diagnostics;

internal static class HttpResilienceDiagnostics {
    public static void RecordExceptionAttempt(ILogger logger, string pipelineName, string target, HttpRetryAttemptContext context, Exception exception) {
        HttpResilienceMetrics.RecordAttempt(pipelineName, context.Key, context.AttemptNumber);
        logger.LogHttpExceptionRetryAttempt(
            pipelineName,
            target,
            context.Key,
            context.AttemptNumber,
            context.MaxRetryAttempts,
            context.Delay.TotalMilliseconds,
            exception);
    }

    public static void RecordResponseAttempt(ILogger logger, string pipelineName, string target, HttpRetryAttemptContext context, int statusCode) {
        HttpResilienceMetrics.RecordAttempt(pipelineName, context.Key, context.AttemptNumber);
        logger.LogHttpResponseRetryAttempt(
            pipelineName,
            target,
            context.Key,
            statusCode,
            context.AttemptNumber,
            context.MaxRetryAttempts,
            context.Delay.TotalMilliseconds);
    }

    public static void RecordRecovered(ILogger logger, string pipelineName, string target, string key, int attempts) {
        HttpResilienceMetrics.RecordRecovered(pipelineName, key, attempts);
        logger.LogHttpRetryRecovered(pipelineName, target, key, attempts);
    }

    public static void RecordExceptionExhausted(ILogger logger, string pipelineName, string target, string key, int attempts, Exception exception) {
        HttpResilienceMetrics.RecordExhausted(pipelineName, key, attempts);
        logger.LogHttpExceptionRetryExhausted(pipelineName, target, key, attempts, exception);
    }

    public static void RecordResponseExhausted(ILogger logger, string pipelineName, string target, string key, int statusCode, int attempts) {
        HttpResilienceMetrics.RecordExhausted(pipelineName, key, attempts);
        logger.LogHttpResponseRetryExhausted(pipelineName, target, key, statusCode, attempts);
    }
}