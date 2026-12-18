using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

internal static class StoreFailureDecisions {
    internal static Func<Exception, RateLimitDecision?> Create(string policyName, string? requestType,
        StoreFailureBehavior behavior, Predicate<Exception> isStoreFailure) =>
        error => {
            if(error is OperationCanceledException or OutOfMemoryException || !isStoreFailure(error)) return null;
            if(behavior == StoreFailureBehavior.FailClosed) {
                RateLimitingMetrics.RecordStoreRejection(policyName, "classified_failure", requestType);
                return RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable);
            }
            RateLimitingMetrics.RecordStoreFallback(policyName, "classified_failure", requestType);
            return RateLimitDecision.Allowed();
        };
}
