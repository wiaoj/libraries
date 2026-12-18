namespace Wiaoj.RateLimiting;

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

/// <summary>Configures active-key and in-flight limits for one partition.</summary>
public interface IConcurrencyPartitionBuilder {
    /// <summary>Limits permits per key and the number of distinct keys with outstanding permits.</summary>
    IConcurrencyPartitionBuilder MaxConcurrency(int permits, int maxActiveKeys = 4096);
}

/// <summary>A partition whose descendants inherit its complete key path.</summary>
public interface IConcurrencyPartitionBuilder<TRequest> : IConcurrencyPartitionBuilder where TRequest : notnull {
    /// <summary>Sets the limit for this path and returns the same typed scope.</summary>
    new IConcurrencyPartitionBuilder<TRequest> MaxConcurrency(int permits, int maxActiveKeys = 4096);

    /// <summary>Adds a conditional branch sharing this partition's full path.</summary>
    IConcurrencyPartitionBuilder<TRequest> When(Func<TRequest, bool> predicate, Action<IConcurrencyPartitionBuilder<TRequest>> configure);

    /// <summary>Creates a child partition and returns its builder.</summary>
    IConcurrencyPartitionBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures a child partition and returns the current scope.</summary>
    IConcurrencyPartitionBuilder<TRequest> PartitionBy<TKey>(
        Func<TRequest, TKey> selector, Action<IConcurrencyPartitionBuilder<TRequest>> configure);
}
