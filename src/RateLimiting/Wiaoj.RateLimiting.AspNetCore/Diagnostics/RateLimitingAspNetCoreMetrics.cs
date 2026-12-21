using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;

namespace Wiaoj.RateLimiting.AspNetCore.Diagnostics;

/// <summary>
/// Metrics owned by the ASP.NET Core integration. Instrument names stay in this package because
/// the core diagnostics types are internal to <c>Wiaoj.RateLimiting</c>.
/// </summary>
internal static class RateLimitingAspNetCoreMetrics {
    private static readonly string Version =
        typeof(RateLimitingAspNetCoreMetrics).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(RateLimitingAspNetCoreMetrics).Assembly.GetName().Version?.ToString() ?? "1.0.0";

    private static readonly Meter Meter = new("Wiaoj.RateLimiting.AspNetCore", Version);
    private static readonly Counter<long> TypedAdmissions = Meter.CreateCounter<long>("rate_limit.http.typed_admissions");

    public static void RecordTypedAdmission(string kind, string outcome, int? depth = null) {
        TagList tags = new() {
            { "rule.kind", kind },
            { "outcome", outcome }
        };
        if(depth is >= 0 and <= 8) tags.Add("rule.depth", depth.Value);
        TypedAdmissions.Add(1, tags);
    }
}
