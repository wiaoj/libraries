#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Configures one scope of a policy over request data.</summary>
public interface IPartitionedRateLimitPolicyBuilder<TRequest> where TRequest : notnull {
    /// <summary>Charges one local bucket per distinct path. The root always uses a single bucket.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> UseTokenBucket(int capacity, TimeSpan window, int maxKeys = 4096);

    /// <summary>Adds a conditional branch sharing the current path. Nonmatching requests skip all descendants.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> When(
        Func<TRequest, bool> predicate, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure);

    /// <summary>Adds a child scope and returns it for further configuration.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures a child scope and returns the current scope.</summary>
    IPartitionedRateLimitPolicyBuilder<TRequest> PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IPartitionedRateLimitPolicyBuilder<TRequest>> configure);
}
