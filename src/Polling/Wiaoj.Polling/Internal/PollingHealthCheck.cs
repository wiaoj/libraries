using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Wiaoj.Polling.Internal;

internal sealed class PollingHealthCheck(
    IPollingControl control,
    TimeProvider clock,
    PollingHealthCheckOptions options) : IHealthCheck {

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) {
        IReadOnlyCollection<PollerStatus> statuses = control.GetStatuses();
        DateTimeOffset now = clock.GetUtcNow();

        HealthStatus worst = HealthStatus.Healthy;
        List<string>? issues = null;
        Dictionary<string, object> data = [with(StringComparer.Ordinal)];

        foreach(PollerStatus s in statuses) {
            data[$"{s.Name}.state"] = s.State.ToString();
            data[$"{s.Name}.leader"] = s.IsLeader;
            data[$"{s.Name}.errors"] = s.ConsecutiveErrors;

            if(s.State == PollerState.Faulted) {
                worst = HealthStatus.Unhealthy;
                (issues ??= []).Add($"{s.Name}: faulted ({s.LastError ?? "unknown"})");
                continue;
            }

            if(s.ConsecutiveErrors >= options.UnhealthyErrorThreshold) {
                worst = HealthStatus.Unhealthy;
                (issues ??= []).Add($"{s.Name}: {s.ConsecutiveErrors} consecutive errors");
                continue;
            }

            if(s.ConsecutiveErrors >= options.DegradedErrorThreshold) {
                if(worst == HealthStatus.Healthy) worst = HealthStatus.Degraded;
                (issues ??= []).Add($"{s.Name}: {s.ConsecutiveErrors} consecutive errors");
                continue;
            }

            if(!s.IsPaused && s.IsLeader && s.State == PollerState.Sleeping
               && s.NextWakeAt is { } next && now - next > options.StallTolerance) {
                if(worst == HealthStatus.Healthy) worst = HealthStatus.Degraded;
                (issues ??= []).Add($"{s.Name}: stalled ({(now - next).TotalSeconds:F1}s overdue)");
            }
        }

        string description = issues is null
            ? $"{statuses.Count} pollers healthy."
            : string.Join("; ", issues);

        return Task.FromResult(new HealthCheckResult(worst, description, data: data));
    }
}
