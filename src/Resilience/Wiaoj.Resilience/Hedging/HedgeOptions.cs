namespace Wiaoj.Resilience;

/// <summary>Timing and a shared extra-attempt budget for an explicitly enabled hedge.</summary>
public sealed class HedgeOptions {
    private static readonly TimeSpan MaximumTimerDuration = TimeSpan.FromMilliseconds(uint.MaxValue - 1L);

    /// <summary>Creates options for one delayed secondary and one total deadline.</summary>
    /// <param name="hedgeDelay">Delay before the secondary is eligible. Must be at least one millisecond.</param>
    /// <param name="totalTimeout">Total operation time, greater than the delay and supported by the timer.</param>
    /// <param name="timeProvider">Time source for monotonic elapsed time and timers.</param>
    /// <param name="budget">The shared admission budget for extra attempts only.</param>
    public HedgeOptions(TimeSpan hedgeDelay, TimeSpan totalTimeout, TimeProvider timeProvider, IRetryBudget budget) {
        Preca.ThrowIfLessThan(hedgeDelay.Ticks, TimeSpan.TicksPerMillisecond, nameof(hedgeDelay));
        Preca.ThrowIfLessThanOrEqualTo(totalTimeout.Ticks, hedgeDelay.Ticks, nameof(totalTimeout));
        Preca.ThrowIfGreaterThan(totalTimeout.Ticks, MaximumTimerDuration.Ticks, nameof(totalTimeout));
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(budget);
        this.HedgeDelay = hedgeDelay;
        this.TotalTimeout = totalTimeout;
        this.TimeProvider = timeProvider;
        this.Budget = budget;
    }

    /// <summary>Gets the wait before the secondary can be considered.</summary>
    public TimeSpan HedgeDelay { get; }

    /// <summary>Gets the overall time budget, including the delay and admission wait.</summary>
    public TimeSpan TotalTimeout { get; }

    /// <summary>Gets the monotonic clock and timer source.</summary>
    public TimeProvider TimeProvider { get; }

    /// <summary>Gets the budget spent only for the extra attempt.</summary>
    public IRetryBudget Budget { get; }
}
