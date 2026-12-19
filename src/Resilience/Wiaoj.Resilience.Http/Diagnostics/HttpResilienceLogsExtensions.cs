
#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130

internal static partial class HttpResilienceLogsExtensions {
    [LoggerMessage(
        EventId = 3101,
        Level = LogLevel.Debug,
        Message = "[HttpRetry:{Pipeline}] {Target} failed for key '{Key}'; scheduling retry {Attempt}/{MaxAttempts} in {DelayMs:F0}ms.")]
    public static partial void LogHttpExceptionRetryAttempt(
        this ILogger logger, string pipeline, string target, string key, int attempt, int maxAttempts, double delayMs, Exception exception);

    [LoggerMessage(
        EventId = 3102,
        Level = LogLevel.Debug,
        Message = "[HttpRetry:{Pipeline}] {Target} returned HTTP {StatusCode} for key '{Key}'; scheduling retry {Attempt}/{MaxAttempts} in {DelayMs:F0}ms.")]
    public static partial void LogHttpResponseRetryAttempt(
        this ILogger logger, string pipeline, string target, string key, int statusCode, int attempt, int maxAttempts, double delayMs);

    [LoggerMessage(
        EventId = 3103,
        Level = LogLevel.Debug,
        Message = "[HttpRetry:{Pipeline}] {Target} for key '{Key}' RECOVERED after {Attempts} retries.")]
    public static partial void LogHttpRetryRecovered(
        this ILogger logger, string pipeline, string target, string key, int attempts);

    [LoggerMessage(
        EventId = 3104,
        Level = LogLevel.Warning,
        Message = "[HttpRetry:{Pipeline}] Retries EXHAUSTED for {Target} (key '{Key}') after {Attempts} retries.")]
    public static partial void LogHttpExceptionRetryExhausted(
        this ILogger logger, string pipeline, string target, string key, int attempts, Exception exception);

    [LoggerMessage(
        EventId = 3105,
        Level = LogLevel.Warning,
        Message = "[HttpRetry:{Pipeline}] Retries EXHAUSTED for {Target} (key '{Key}') with HTTP {StatusCode} after {Attempts} retries.")]
    public static partial void LogHttpResponseRetryExhausted(
        this ILogger logger, string pipeline, string target, string key, int statusCode, int attempts);
}