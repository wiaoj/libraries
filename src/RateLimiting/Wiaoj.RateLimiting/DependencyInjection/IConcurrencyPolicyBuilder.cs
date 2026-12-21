#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Configures a policy-wide limit and any independently keyed child rules.</summary>
public interface IConcurrencyPolicyBuilder<TRequest> where TRequest : notnull {
    /// <summary>Limits all requests sharing this policy instance.</summary>
    IConcurrencyPolicyBuilder<TRequest> MaxConcurrency(int permits);

    /// <summary>Adds a policy-wide branch applied only to matching requests.</summary>
    IConcurrencyPolicyBuilder<TRequest> When(Func<TRequest, bool> predicate, Action<IConcurrencyPolicyBuilder<TRequest>> configure);

    /// <summary>Chooses one independent limit per selected key.</summary>
    IConcurrencyPartitionBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures the limit per selected key and returns the policy builder.</summary>
    IConcurrencyPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector, Action<IConcurrencyPartitionBuilder<TRequest>> configure);
}

