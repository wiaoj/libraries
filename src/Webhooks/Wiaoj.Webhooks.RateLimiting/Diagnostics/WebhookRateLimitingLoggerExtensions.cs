#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Structured compile-time zero-allocation logging extension methods for outbound webhook rate limiting middleware.
/// </summary>
internal static partial class WebhookRateLimitingLoggerExtensions {
    [LoggerMessage(
        EventId = 4301,
        Level = LogLevel.Warning,
        Message = "Rate limit exceeded for webhook endpoint '{EndpointId}'. Re-enqueuing delivery with delay {RetryAfterMs:F0}ms.")]
    public static partial void LogRateLimitExceeded(
        this ILogger logger,
        string endpointId,
        double retryAfterMs);
}