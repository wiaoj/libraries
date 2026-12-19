#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130

internal static partial class ServiceDiscoveryBridgeLogs {
    [LoggerMessage(EventId = 1, Level = LogLevel.Debug,
        Message = "The discovery subscription ended; starting a new incarnation.")]
    internal static partial void SubscriptionEnded(this ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning,
        Message = "The discovery subscription failed; starting a new incarnation after a bounded pause.")]
    internal static partial void SubscriptionFailed(this ILogger logger, Exception error);
}
