using Microsoft.Extensions.DependencyInjection;

#pragma warning disable IDE0130 // Namespace does not match folder structure - The public builder contract lives in the package root namespace; only its implementation is grouped under DependencyInjection.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Root builder for registering and configuring rate limiting policies.
/// </summary>
public interface IRateLimitingBuilder {
    /// <summary>
    /// Gets the application service collection being configured.
    /// </summary>
    IServiceCollection Services { get; }

    /// <summary>
    /// Registers a named rate limiting policy using a configuration action.
    /// </summary>
    /// <param name="policyName">The unique policy name.</param>
    /// <param name="configure">The policy configuration action.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    IRateLimitingBuilder AddPolicy(string policyName, Action<IRateLimitPolicyBuilder> configure);

    /// <summary>
    /// Configures the default fallback policy used when no policy name is specified.
    /// </summary>
    /// <param name="configure">The policy configuration action.</param>
    /// <returns>The builder instance for fluent chaining.</returns>
    IRateLimitingBuilder UseDefaultPolicy(Action<IRateLimitPolicyBuilder> configure);
}