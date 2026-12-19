#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.RateLimiting.AspNetCore;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Specifies that rate limiting should be disabled for the targeted endpoint or controller.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class DisableRateLimitingAttribute : Attribute { }
