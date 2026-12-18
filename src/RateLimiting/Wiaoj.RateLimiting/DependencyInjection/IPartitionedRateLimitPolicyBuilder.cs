namespace Wiaoj.RateLimiting;

/// <summary>Configures one scope of a policy over request data.</summary>
public interface IPartitionedRateLimitPolicyBuilder<TRequest> where TRequest : notnull {
    /// <summary>Charges one local bucket per distinct path. The root always uses a single bucket.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> UseTokenBucket(int capacity, TimeSpan window, int maxKeys = 4096);

    /// <summary>Adds a child scope and returns it for further configuration.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures a child scope and returns the current scope.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure);
}
