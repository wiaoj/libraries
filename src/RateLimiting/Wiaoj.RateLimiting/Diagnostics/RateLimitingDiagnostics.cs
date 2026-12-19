using Microsoft.Extensions.Logging;

namespace Wiaoj.RateLimiting.Diagnostics;

/// <summary>
/// Internal diagnostics facade coordinating metrics and logging for rate limiting.
/// </summary>
internal static class RateLimitingDiagnostics {
    public static void RecordDecision(
        ILogger logger,
        string algorithm,
        int cost,
        RateLimitDecision decision,
        string policy = "Default", string? requestType = null) {

        RateLimitingMetrics.RecordDecision(policy, algorithm, decision, cost, requestType);

        if(decision.IsAllowed) {
            logger.LogAcquireAllowed(algorithm, cost, decision.Remaining);
        }
        else {
            double? retryAfterSec = decision.RetryAfter?.TotalSeconds;
            logger.LogAcquireDenied(algorithm, cost, decision.RejectionReason, retryAfterSec, decision.Remaining);
        }
    }

    public static void RecordQueueSuspended(
        ILogger logger,
        string algorithm,
        int cost,
        TimeSpan waitDuration,
        string policy = "Default") {

        double ms = waitDuration.TotalMilliseconds;
        RateLimitingMetrics.RecordQueueWait(policy, algorithm, ms);
        logger.LogQueueSuspended(algorithm, ms, cost);
    }

    public static void RecordQueueReleased(
        ILogger logger,
        string algorithm,
        TimeSpan elapsedWait) {
        logger.LogQueueReleased(algorithm, elapsedWait.TotalMilliseconds);
    }

    public static void RecordRollback(
        ILogger logger,
        string algorithm,
        int cost,
        string reason) {
        logger.LogRollbackExecuted(algorithm, cost, reason);
    }

    public static void RecordQueueCancelled(
        ILogger logger,
        string algorithm,
        int cost) {
        logger.LogQueueCancelled(algorithm, cost);
    }
}