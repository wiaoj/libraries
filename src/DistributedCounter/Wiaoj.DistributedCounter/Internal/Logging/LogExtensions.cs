using Microsoft.Extensions.Logging;

namespace Wiaoj.DistributedCounter.Internal.Logging;

internal static partial class LogExtensions {
    [LoggerMessage(
       EventId = 101,
       Level = LogLevel.Debug,
       Message = "Batch flush completed. Items: {Count}, Duration: {DurationMs}ms")]
    public static partial void LogBatchFlushCompleted(this ILogger logger, int count, double durationMs);

    [LoggerMessage(
        EventId = 102,
        Level = LogLevel.Debug,
        Message = "Self-Healing triggered! Key: {Key}. Expected: {Expected}, Actual from Redis: {Actual}. Drift: {Drift}")]
    public static partial void LogSelfHealing(this ILogger logger, string key, long expected, long actual, long drift);

    [LoggerMessage(
        EventId = 103,
        Level = LogLevel.Warning,
        Message = "AutoFlushInterval is zero or negative. Background flush service is disabled.")]
    public static partial void LogAutoFlushDisabled(this ILogger logger);

    [LoggerMessage(
        EventId = 104,
        Level = LogLevel.Debug,
        Message = "Skipping final distributed counter flush because shutdown did not leave time to drain.")]
    public static partial void LogSkipFinalFlush(this ILogger logger);

    [LoggerMessage(
        EventId = 105,
        Level = LogLevel.Debug,
        Message = "Shutdown stopped waiting for the distributed counter flush.")]
    public static partial void LogShutdownWaitStopped(this ILogger logger);

    [LoggerMessage(
        EventId = 106,
        Level = LogLevel.Information,
        Message = "Application is stopping. Performing final distributed counter flush...")]
    public static partial void LogFinalFlushStarting(this ILogger logger);

    [LoggerMessage(
        EventId = 107,
        Level = LogLevel.Debug,
        Message = "The final distributed counter flush was canceled during shutdown.")]
    public static partial void LogFinalFlushCanceled(this ILogger logger);

    [LoggerMessage(
        EventId = 108,
        Level = LogLevel.Warning,
        Message = "Buffered counter {CounterKey} has an unknown storage outcome for delta {Delta}.")]
    public static partial void LogUnknownBufferedOutcome(this ILogger logger, string counterKey, long delta);

    [LoggerMessage(
        EventId = 109,
        Level = LogLevel.Warning,
        Message = "Distributed counter flush returned {NotApplied} unapplied updates and {Unknown} unknown outcomes. Only confirmed unapplied updates are eligible for automatic retry.")]
    public static partial void LogPartialFlushOutcome(this ILogger logger, int notApplied, int unknown);

    [LoggerMessage(
        EventId = 201,
        Level = LogLevel.Error,
        Message = "Distributed counter batch flush failed. Updates acquired: {Acquired}; confirmed unapplied: {NotApplied}; unknown: {Unknown}.")]
    public static partial void LogBatchFlushFailed(this ILogger logger, Exception ex, int acquired, int notApplied, int unknown);

    [LoggerMessage(
        EventId = 202,
        Level = LogLevel.Error,
        Message = "Redis synchronization failed. Rolling back {Count} counters to local buffer.")]
    public static partial void LogFlushFailed(this ILogger logger, int count, Exception ex);

    [LoggerMessage(
        EventId = 203,
        Level = LogLevel.Error,
        Message = "Critical failure occurred during the distributed counter auto-flush loop.")]
    public static partial void LogAutoFlushLoopFailed(this ILogger logger, Exception ex);

    [LoggerMessage(
        EventId = 204,
        Level = LogLevel.Error,
        Message = "Final batch flush failed during shutdown.")]
    public static partial void LogFinalFlushFailed(this ILogger logger, Exception ex);
}
