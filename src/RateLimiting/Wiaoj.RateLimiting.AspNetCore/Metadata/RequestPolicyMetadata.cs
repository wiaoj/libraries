using Microsoft.AspNetCore.Http;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting.AspNetCore;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Endpoint metadata that acquires a typed admission for the current request.
/// </summary>
internal abstract class RequestPolicyMetadata {
    /// <summary>Gets the short kind reported in admission metrics.</summary>
    internal abstract string Kind { get; }

    /// <summary>Acquires the policy represented by this metadata.</summary>
    /// <param name="context">The current HTTP context.</param>
    /// <param name="cost">The positive request cost.</param>
    /// <returns>The admission or rejection.</returns>
    internal abstract ValueTask<ConcurrencyAcquisition> AcquireAsync(HttpContext context, int cost);
}
