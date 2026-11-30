namespace Wiaoj.Resilience;

/// <summary>
/// Factory contract for creating and resolving configured <see cref="IRetryStrategy"/> instances.
/// </summary>
public interface IRetryStrategyFactory {
    /// <summary>Resolves a retry strategy configured for the strongly-typed policy tag.</summary>
    /// <typeparam name="TPolicy">The marker type for the registered policy.</typeparam>
    /// <returns>The configured retry strategy.</returns>
    IRetryStrategy Create<TPolicy>() where TPolicy : notnull;

    /// <summary>Resolves a retry strategy registered under the specified policy name.</summary>
    /// <param name="policyName">The registered name of the retry policy.</param>
    /// <returns>The configured retry strategy.</returns>
    IRetryStrategy Create(string policyName);

    /// <summary>Resolves the default fallback retry strategy.</summary>
    /// <returns>The configured retry strategy.</returns>
    IRetryStrategy Create();
}