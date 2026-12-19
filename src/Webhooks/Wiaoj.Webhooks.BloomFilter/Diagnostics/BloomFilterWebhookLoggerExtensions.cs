using Wiaoj.Webhooks;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Structured high-performance logging extension methods for the Bloom Filter Webhook deduplication middleware.
/// Uses [LoggerMessage] source generator.
/// </summary>
public static partial class BloomFilterWebhookLoggerExtensions {

    /// <summary>Logs that a duplicate webhook event was suppressed by the Bloom Filter.</summary>
    [LoggerMessage(
        EventId = 3201,
        Level = LogLevel.Debug,
        Message = "Duplicate webhook event detected for endpoint '{EndpointId}' with deduplication key '{DeduplicationKey}'. Delivery skipped.")]
    public static partial void LogDuplicateEventSkipped(this ILogger logger, WebhookEndpointId endpointId, string deduplicationKey);
}
