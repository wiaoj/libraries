using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wiaoj.Polling;
using Wiaoj.Polling.Internal;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public static class PollingHealthCheckBuilderExtensions {
    public static IHealthChecksBuilder AddWiaojPolling(
        this IHealthChecksBuilder builder,
        Action<PollingHealthCheckOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);
        return builder.AddWiaojPolling("wiaoj-polling", configure, null, null, null);
    }

    public static IHealthChecksBuilder AddWiaojPolling(
        this IHealthChecksBuilder builder,
        string name = "wiaoj-polling",
        Action<PollingHealthCheckOptions>? configure = null,
        HealthStatus? failureStatus = null,
        IEnumerable<string>? tags = null,
        TimeSpan? timeout = null) {

        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNullOrWhiteSpace(name);

        PollingHealthCheckOptions options = new();
        configure?.Invoke(options);
        if(options.DegradedErrorThreshold <= 0)
            throw new ArgumentOutOfRangeException(nameof(configure), "DegradedErrorThreshold must be positive.");
        if(options.UnhealthyErrorThreshold < options.DegradedErrorThreshold)
            throw new ArgumentOutOfRangeException(nameof(configure), "UnhealthyErrorThreshold must be at least DegradedErrorThreshold.");
        if(options.StallTolerance < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(configure), "StallTolerance cannot be negative.");

        return builder.Add(new HealthCheckRegistration(
            name,
            sp => new PollingHealthCheck(
                sp.GetRequiredService<IPollingControl>(),
                sp.GetRequiredService<TimeProvider>(),
                options),
            failureStatus,
            tags,
            timeout));
    }
}
