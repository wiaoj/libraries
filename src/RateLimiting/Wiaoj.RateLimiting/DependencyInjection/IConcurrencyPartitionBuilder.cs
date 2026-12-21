#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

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
