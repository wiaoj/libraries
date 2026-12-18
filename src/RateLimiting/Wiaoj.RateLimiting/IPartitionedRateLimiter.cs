namespace Wiaoj.RateLimiting;

/// <summary>A keyed singleton that evaluates one typed request against a configured tree of quotas.</summary>
public interface IPartitionedRateLimiter<in TRequest> where TRequest : notnull {
    /// <summary>Charges ancestors first, then sibling subtrees in declaration order. Stops at the first denial and retains earlier charges.</summary>
    ValueTask<RateLimitDecision> TryAcquireAsync(TRequest request, int cost = 1, CancellationToken cancellationToken = default);

    /// <summary>Removes fully replenished idle buckets and returns the number removed.</summary>
    int PruneIdle();
}
