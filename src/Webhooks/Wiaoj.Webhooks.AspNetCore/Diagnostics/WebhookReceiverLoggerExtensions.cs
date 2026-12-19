using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Structured zero-allocation logging extensions for the inbound webhook receiver engine.
/// </summary>
public static partial class WebhookReceiverLoggerExtensions {
    private static readonly Action<ILogger, string, Exception?> InboundReceivedWithoutRoute = LoggerMessage.Define<string>(
        LogLevel.Debug, new EventId(7001, nameof(LogInboundWebhookReceived)),
        "Received inbound webhook request for event '{EventName}'.");

    private static readonly Action<ILogger, Exception?> SignatureFailedWithoutRoute = LoggerMessage.Define(
        LogLevel.Warning, new EventId(7002, nameof(LogInboundSignatureVerificationFailed)),
        "Inbound webhook signature verification failed. Request rejected with 401 Unauthorized.");

    private static readonly Action<ILogger, Exception?> DuplicateSkippedWithoutKey = LoggerMessage.Define(
        LogLevel.Debug, new EventId(7003, nameof(LogInboundDuplicateSkipped)),
        "Duplicate inbound webhook intercepted. Skipping execution and returning 200 OK.");

    // RoutePattern.RawText comes from endpoint configuration and contains no bound request values.
    internal static string? GetConfiguredRouteTemplate(HttpContext context) {
        return (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
    }

    internal static void LogInboundWebhookReceivedForRoute(this ILogger logger, string eventName, string? routeTemplate) {
        if(string.IsNullOrEmpty(routeTemplate)) {
            InboundReceivedWithoutRoute(logger, eventName, null);
        } else {
            logger.LogInboundWebhookReceived(eventName, routeTemplate);
        }
    }

    internal static void LogInboundSignatureVerificationFailedForRoute(this ILogger logger, string? routeTemplate) {
        if(string.IsNullOrEmpty(routeTemplate)) {
            SignatureFailedWithoutRoute(logger, null);
        } else {
            logger.LogInboundSignatureVerificationFailed(routeTemplate);
        }
    }

    internal static void LogInboundDuplicateSkippedWithoutKey(this ILogger logger) {
        DuplicateSkippedWithoutKey(logger, null);
    }

    internal static void LogInboundMissingDiscriminator(this ILogger logger, string? routeTemplate) {
        if(string.IsNullOrEmpty(routeTemplate)) {
            logger.LogInformation("Inbound webhook contained no extractable event discriminator. Ignored with 200 OK.");
        } else {
            logger.LogInformation("Inbound webhook on route '{RouteTemplate}' contained no extractable event discriminator. Ignored with 200 OK.", routeTemplate);
        }
    }

    internal static void LogInboundUnregisteredEvent(this ILogger logger, string? routeTemplate) {
        if(string.IsNullOrEmpty(routeTemplate)) {
            logger.LogInformation("Inbound webhook has no registered handler. Ignored with 200 OK.");
        } else {
            logger.LogInformation("Inbound webhook on route '{RouteTemplate}' has no registered handler. Ignored with 200 OK.", routeTemplate);
        }
    }

    /// <summary>Logs that an incoming webhook request was received.</summary>
    [LoggerMessage(
        EventId = 7001,
        Level = LogLevel.Debug,
        Message = "Received inbound webhook request for event '{EventName}' on path '{Path}'.")]
    public static partial void LogInboundWebhookReceived(this ILogger logger, string eventName, string path);

    /// <summary>Logs that an inbound webhook was rejected due to signature verification failure.</summary>
    [LoggerMessage(
        EventId = 7002,
        Level = LogLevel.Warning,
        Message = "Inbound webhook signature verification failed on path '{Path}'. Request rejected with 401 Unauthorized.")]
    public static partial void LogInboundSignatureVerificationFailed(this ILogger logger, string path);

    /// <summary>Logs that an incoming webhook was detected as duplicate and safely suppressed.</summary>
    [LoggerMessage(
        EventId = 7003,
        Level = LogLevel.Debug,
        Message = "Duplicate inbound webhook intercepted with key '{IdempotencyKey}'. Skipping execution and returning 200 OK.")]
    public static partial void LogInboundDuplicateSkipped(this ILogger logger, string idempotencyKey);

    /// <summary>Logs that an incoming webhook was successfully processed.</summary>
    [LoggerMessage(
        EventId = 7004,
        Level = LogLevel.Debug,
        Message = "Inbound webhook event '{EventName}' successfully processed in {DurationMs:F2}ms.")]
    public static partial void LogInboundWebhookProcessed(this ILogger logger, string eventName, double durationMs);
}