using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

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
