using Wiaoj.LoadBalancing.Internal;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;

namespace Wiaoj.LoadBalancing;

/// <summary>Controls the initial relative weight and linear warm-up of a newly eligible backend.</summary>
public sealed class SlowStartOptions {
    public SlowStartOptions(TimeSpan duration, Percentage initialWeight) {
        Preca.ThrowIfLessThanOrEqualTo(duration.Ticks, 0L, nameof(duration));
        Preca.ThrowIfGreaterThan(duration.Ticks, TimeSpan.TicksPerDay, nameof(duration));
        Preca.ThrowIfInvalidSlowStartWeight(initialWeight, nameof(initialWeight));

        Duration = duration;
        InitialWeight = initialWeight;
    }

    public TimeSpan Duration { get; }
    public Percentage InitialWeight { get; }
}
