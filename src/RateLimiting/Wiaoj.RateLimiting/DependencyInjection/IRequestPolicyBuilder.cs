#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Configures one scope of a typed request policy.</summary>
public interface IRequestPolicyBuilder<TRequest> where TRequest : notnull {
    /// <summary>Reserves one local permit per request at this scope, independently of quota cost.</summary>
    IRequestPolicyBuilder<TRequest> MaxConcurrency(int permits, int maxActiveKeys = 4096);

    /// <summary>Charges a named algorithm registered with AddPolicy(string, ...).</summary>
    IRequestPolicyBuilder<TRequest> UsePolicy(string policyName);

    /// <summary>Charges a fixed window using the configured counter storage.</summary>
    IRequestPolicyBuilder<TRequest> UseFixedWindow(int limit, TimeSpan window);

    /// <summary>Charges a weighted sliding window using the configured counter storage.</summary>
    IRequestPolicyBuilder<TRequest> UseSlidingWindow(int limit, TimeSpan window);

    /// <summary>Charges a bounded, process-local token bucket at this scope.</summary>
    IRequestPolicyBuilder<TRequest> UseTokenBucket(int capacity, TimeSpan window, int maxKeys = 4096);

    /// <summary>Handles classified counter errors reported by an <see cref="IStoreBackedRateLimitAlgorithm"/> at this scope.</summary>
    /// <remarks>First resolution fails if the outermost named algorithm does not support this contract.</remarks>
    IRequestPolicyBuilder<TRequest> OnStoreFailure(StoreFailureBehavior behavior, Predicate<Exception> isStoreFailure);

    /// <summary>Returns a child scope partitioned by the selected key.</summary>
    IRequestPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures a child partition and returns this scope.</summary>
    IRequestPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector, Action<IRequestPolicyBuilder<TRequest>> configure);

    /// <summary>Configures an additional branch that inherits this path when the predicate matches.</summary>
    IRequestPolicyBuilder<TRequest> When(Func<TRequest, bool> predicate, Action<IRequestPolicyBuilder<TRequest>> configure);
}
