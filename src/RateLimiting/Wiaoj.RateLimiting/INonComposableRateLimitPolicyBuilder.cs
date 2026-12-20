using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting;

/// <summary>
/// A policy builder that can register an algorithm owning its admission: no decorator may
/// wrap it and built-in policy composition cannot reuse it.
/// </summary>
/// <remarks>
/// Implemented for top-level named policies. Prefer
/// <see cref="RateLimitPolicyBuilderExtensions.UseNonComposableAlgorithm"/> over casting.
/// </remarks>
public interface INonComposableRateLimitPolicyBuilder {
    /// <summary>Registers the algorithm without decorators or reuse in policy composition.</summary>
    /// <param name="factory">The algorithm factory delegate.</param>
    /// <returns>The policy builder instance for chaining.</returns>
    IRateLimitPolicyBuilder UseNonComposableAlgorithm(Func<IServiceProvider, IRateLimitAlgorithm> factory);
}
