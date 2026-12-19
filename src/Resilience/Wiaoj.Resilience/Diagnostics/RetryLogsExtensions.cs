
#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130

internal static partial class RetryLogsExtensions {
    [LoggerMessage(
        EventId = 3001,
        Level = LogLevel.Debug,
        Message = "[Retry] Execution failed for key '{Key}'; scheduling retry {Attempt}/{MaxAttempts} in {DelayMs:F0}ms.")]
    public static partial void LogRetryExceptionAttempt(
        this ILogger logger, string key, int attempt, int maxAttempts, double delayMs, Exception exception);

    [LoggerMessage(
        EventId = 3002,
        Level = LogLevel.Debug,
        Message = "[Retry] Key '{Key}' RECOVERED after {Attempts} retries.")]
    public static partial void LogRetryRecovered(
        this ILogger logger, string key, int attempts);

    [LoggerMessage(
        EventId = 3003,
        Level = LogLevel.Warning,
        Message = "[Retry] Retries EXHAUSTED for key '{Key}' after {Attempts} retries.")]
    public static partial void LogRetryExceptionExhausted(
        this ILogger logger, string key, int attempts, Exception exception);

    [LoggerMessage(
        EventId = 3004,
        Level = LogLevel.Debug,
        Message = "[Retry] Execution returned a retryable result for key '{Key}'; scheduling retry {Attempt}/{MaxAttempts} in {DelayMs:F0}ms.")]
    public static partial void LogRetryResultAttempt(
        this ILogger logger, string key, int attempt, int maxAttempts, double delayMs);

    [LoggerMessage(
        EventId = 3005,
        Level = LogLevel.Warning,
        Message = "[Retry] Retries EXHAUSTED with retryable result for key '{Key}' after {Attempts} retries.")]
    public static partial void LogRetryResultExhausted(
        this ILogger logger, string key, int attempts);
}