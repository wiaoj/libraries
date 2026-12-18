namespace Wiaoj.RateLimiting;

/// <summary>Choose a policy-wide limit or one partitioned limit.</summary>
public interface IConcurrencyPolicyBuilder<TRequest> where TRequest : notnull {
    /// <summary>Limits all requests sharing this policy instance.</summary>
    IConcurrencyPolicyBuilder<TRequest> MaxConcurrency(int permits);

    /// <summary>Chooses one independent limit per selected key.</summary>
    IConcurrencyPartitionBuilder PartitionBy<TKey>(Func<TRequest, TKey> selector);

    /// <summary>Configures the limit per selected key and returns the policy builder.</summary>
    IConcurrencyPolicyBuilder<TRequest> PartitionBy<TKey>(Func<TRequest, TKey> selector, Action<IConcurrencyPartitionBuilder> configure);
}

/// <summary>Configures active-key and in-flight limits for one partition.</summary>
public interface IConcurrencyPartitionBuilder {
    /// <summary>Limits permits per key and the number of distinct keys with outstanding permits.</summary>
    IConcurrencyPartitionBuilder MaxConcurrency(int permits, int maxActiveKeys = 4096);
}
