

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.Logging;
#pragma warning restore IDE0130

internal static partial class PollingLog {
    [LoggerMessage(EventId = 1000, Level = LogLevel.Information,
        Message = "'{Poller}' paused.")]
    internal static partial void LogPaused(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "'{Poller}' resumed.")]
    internal static partial void LogResumed(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Error,
        Message = "'{Poller}' failed while stopping.")]
    internal static partial void LogStopFailed(this ILogger logger, string poller, Exception exception);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Error,
        Message = "'{Poller}' failed to initialize lifecycle ({Count} consecutive errors); retrying in {Delay}.")]
    internal static partial void LogLifecycleInitializationFailed(this ILogger logger, string poller, int count, TimeSpan delay, Exception exception);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Error,
        Message = "'{Poller}' failed in OnLeadershipLostAsync.")]
    internal static partial void LogLeadershipLostCallbackFailed(this ILogger logger, string poller, Exception exception);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Error,
        Message = "'{Poller}' failed to acquire leadership ({Count} consecutive errors); retrying in {Delay}.")]
    internal static partial void LogLeadershipAcquireFailed(this ILogger logger, string poller, int count, TimeSpan delay, Exception exception);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Information,
        Message = "'{Poller}' acquired leadership (key: {Key}).")]
    internal static partial void LogLeadershipAcquired(this ILogger logger, string poller, string? key);

    [LoggerMessage(EventId = 1007, Level = LogLevel.Error,
        Message = "'{Poller}' failed in leader loop ({Count} consecutive errors).")]
    internal static partial void LogLeaderLoopFailed(this ILogger logger, string poller, int count, Exception exception);

    [LoggerMessage(EventId = 1008, Level = LogLevel.Warning,
        Message = "'{Poller}' leadership lock was lost via LockLostToken (key: {Key}).")]
    internal static partial void LogLeadershipLockLost(this ILogger logger, string poller, string? key);

    [LoggerMessage(EventId = 1009, Level = LogLevel.Error,
        Message = "'{Poller}' failed while draining work before releasing leadership.")]
    internal static partial void LogLeadershipDrainFailed(this ILogger logger, string poller, Exception exception);

    [LoggerMessage(EventId = 1010, Level = LogLevel.Warning,
        Message = "'{Poller}' could not release leadership lease (key: {Key}).")]
    internal static partial void LogLeadershipReleaseFailed(this ILogger logger, string poller, string? key, Exception exception);

    [LoggerMessage(EventId = 1011, Level = LogLevel.Error,
        Message = "'{Poller}' poll tick failed ({Count} consecutive errors); retrying in {Delay}.")]
    internal static partial void LogTickFailed(this ILogger logger, string poller, int count, TimeSpan delay, Exception exception);

    [LoggerMessage(EventId = 1012, Level = LogLevel.Warning,
        Message = "'{Poller}' leadership lock was lost (key: {Key}).")]
    internal static partial void LogLeadershipRenewalLost(this ILogger logger, string poller, string? key);

    [LoggerMessage(EventId = 1013, Level = LogLevel.Warning,
        Message = "'{Poller}' leadership renewal encountered a transient error; retrying before TTL expires.")]
    internal static partial void LogLeadershipRenewalFailed(this ILogger logger, string poller, Exception exception);

    [LoggerMessage(EventId = 1014, Level = LogLevel.Error,
        Message = "'{Poller}' leadership renewal deadline exceeded; relinquishing leadership.")]
    internal static partial void LogLeadershipRenewalDeadlineExceeded(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1015, Level = LogLevel.Warning,
        Message = "'{Poller}': LeaderKey is configured without Claim. During leadership failover or transient lock loss, " +
                "the same item may execute on two instances. Configure Claim (conditional UPDATE) for critical workloads.")]
    internal static partial void LogLeaderWithoutClaim(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1016, Level = LogLevel.Debug,
        Message = "'{Poller}' reached the look-ahead buffer limit ({Max}).")]
    internal static partial void LogLookAheadLimitReached(this ILogger logger, string poller, int max);

    [LoggerMessage(EventId = 1017, Level = LogLevel.Debug,
        Message = "'{Poller}' skipped item claim (key: {Key}); stale or claimed by another instance.")]
    internal static partial void LogItemClaimSkipped(this ILogger logger, string poller, object key);

    [LoggerMessage(EventId = 1018, Level = LogLevel.Error,
        Message = "'{Poller}' failed to process item (key: {Key}); will retry on next refresh if still due.")]
    internal static partial void LogItemProcessingFailed(this ILogger logger, string poller, object key, Exception exception);

    [LoggerMessage(EventId = 1019, Level = LogLevel.Warning,
        Message = "'{Poller}' still has running items at shutdown (grace period expired); cancelling handlers.")]
    internal static partial void LogItemGracePeriodExpired(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1020, Level = LogLevel.Warning,
        Message = "'{Poller}' host ShutdownTimeout reached; cancelling running items.")]
    internal static partial void LogItemShutdownDeadlineReached(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1021, Level = LogLevel.Warning,
        Message = "'{Poller}' cancelled items did not unwind within {Window}.")]
    internal static partial void LogItemUnwindDeadlineReached(this ILogger logger, string poller, TimeSpan window);

    [LoggerMessage(EventId = 1022, Level = LogLevel.Warning,
        Message = "'{Poller}' active tick grace period expired at shutdown; cancelling.")]
    internal static partial void LogTickGracePeriodExpired(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1023, Level = LogLevel.Warning,
        Message = "'{Poller}' host ShutdownTimeout reached; cancelling active tick.")]
    internal static partial void LogTickShutdownDeadlineReached(this ILogger logger, string poller);

    [LoggerMessage(EventId = 1024, Level = LogLevel.Error,
        Message = "'{Poller}' failed while cancelling active tick on shutdown.")]
    internal static partial void LogTickCancellationFailed(this ILogger logger, string poller, Exception exception);

    [LoggerMessage(EventId = 1025, Level = LogLevel.Warning,
        Message = "'{Poller}' cancelled active tick did not unwind within {Window}; detaching.")]
    internal static partial void LogTickUnwindDeadlineReached(this ILogger logger, string poller, TimeSpan window);

    [LoggerMessage(EventId = 1026, Level = LogLevel.Warning,
        Message = "Polling host deadline reached; some callbacks may still be running.")]
    internal static partial void LogHostShutdownDeadlineReached(this ILogger logger);

    [LoggerMessage(EventId = 1027, Level = LogLevel.Critical,
        Message = "Poller '{Poller}' terminated with an unhandled error.")]
    internal static partial void LogPollerTerminated(this ILogger logger, string poller, Exception exception);

    [LoggerMessage(EventId = 1028, Level = LogLevel.Error,
        Message = "Wake source '{Source}' failed; restarting in 5s.")]
    internal static partial void LogWakeSourceFailed(this ILogger logger, string source, Exception exception);
}
