using Wiaoj.Extensions;

namespace Wiaoj.Polling;

public sealed class PollingHealthCheckOptions {
    public int DegradedErrorThreshold { get; set; } = 1;
    public int UnhealthyErrorThreshold { get; set; } = 3;

    /// <summary>An active leader sleeping past its expected wake time by more than this tolerance is marked Degraded.</summary>
    public TimeSpan StallTolerance { get; set; } = 30.Seconds();
}
