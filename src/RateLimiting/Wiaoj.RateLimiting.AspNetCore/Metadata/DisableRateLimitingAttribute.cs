#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting.AspNetCore;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Specifies that rate limiting should be disabled for the targeted endpoint or controller.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class DisableRateLimitingAttribute : Attribute { }
