namespace Wiaoj.Resilience;

/// <summary>
/// Configuration container holding registered retry strategy policy factories.
/// </summary>
public sealed class RetryResilienceOptions {
    /// <summary>
    /// Gets the registered named retry policy factories indexed by policy name.
    /// </summary>
    public Dictionary<string, Func<IServiceProvider, IRetryStrategy>> Policies { get; init; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the registered strongly-typed retry policy factories indexed by marker type.
    /// </summary>
    public Dictionary<Type, Func<IServiceProvider, IRetryStrategy>> TypedPolicies { get; init; } = [];

    /// <summary>
    /// Gets or sets the fallback default retry strategy factory delegate.
    /// </summary>
    public Func<IServiceProvider, IRetryStrategy>? DefaultPolicy { get; set; }
}