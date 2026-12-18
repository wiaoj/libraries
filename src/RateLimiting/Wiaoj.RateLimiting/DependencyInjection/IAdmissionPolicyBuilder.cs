namespace Wiaoj.RateLimiting;

/// <summary>Configures one scope of a typed admission policy.</summary>
public interface IAdmissionPolicyBuilder<TRequest> where TRequest : notnull {
    /// <summary>Reserves one local permit per request at this scope, independently of quota cost.</summary>
    IAdmissionPolicyBuilder<TRequest> MaxConcurrency(int permits, int maxActiveKeys = 4096);

    /// <summary>Charges an existing named policy with an isolated key for this scope.</summary>
    IAdmissionPolicyBuilder<TRequest> UsePolicy(string policyName);

    /// <summary>Charges a bounded, process-local token bucket at this scope.</summary>
    IAdmissionPolicyBuilder<TRequest> UseTokenBucket(int capacity, TimeSpan window, int maxKeys = 4096);

    /// <summary>Handles classified counter errors reported by an <see cref="IStoreBackedRateLimitAlgorithm"/> at this scope.</summary>
    IAdmissionPolicyBuilder<TRequest> OnStoreFailure(StoreFailureBehavior behavior, Predicate<Exception> isStoreFailure);

    /// <summary>Returns a child scope partitioned by the selected key.</summary>
    IAdmissionPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures a child partition and returns this scope.</summary>
    IAdmissionPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector, Action<IAdmissionPolicyBuilder<TRequest>> configure);

    /// <summary>Configures an additional branch that inherits this path when the predicate matches.</summary>
    IAdmissionPolicyBuilder<TRequest> When(Func<TRequest, bool> predicate, Action<IAdmissionPolicyBuilder<TRequest>> configure);
}
