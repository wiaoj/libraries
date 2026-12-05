namespace Wiaoj.LoadBalancing;

/// <summary>Joins concurrent callers for the same equivalent operation key.</summary>
public interface ICoalescingExecutor<TKey, TResult> where TKey : notnull {
    /// <summary>Runs or joins one operation. Cancellation stops this caller's wait only.</summary>
    Task<CoalescingResult<TResult>> ExecuteAsync(TKey key, CancellationToken cancellationToken = default);
}
