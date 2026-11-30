namespace Wiaoj.Resilience;

/// <summary>
/// Factory contract for creating and resolving configured <see cref="ITimeoutStrategy"/> instances.
/// </summary>
/// <remarks>
/// The built-in factory shares one strategy per registered name and one default strategy
/// for all unregistered names within a service provider. Registered strategies must support concurrent use.
/// </remarks>
public interface ITimeoutStrategyFactory {
    /// <summary>Creates or resolves a timeout strategy configured for the strongly-typed policy tag.</summary>
    ITimeoutStrategy Create<TPolicy>() where TPolicy : notnull;

    /// <summary>Creates or resolves a timeout strategy by policy name.</summary>
    ITimeoutStrategy Create(string policyName);
}