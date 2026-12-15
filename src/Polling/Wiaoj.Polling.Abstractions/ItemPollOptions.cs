using Wiaoj.Extensions;

namespace Wiaoj.Polling;

/// <summary>
/// Item mode: schedules items in an in-memory min-heap and dispatches them when due.
/// Data access, claiming, and persistence remain under caller control.
/// </summary>
public sealed class ItemPollOptions<T> : PollOptionsBase where T : class {
    /// <summary>Interval at which the look-ahead window is refreshed from the backing store.</summary>
    public TimeSpan RefreshEvery { get; set; } = 1.Minutes();

    /// <summary>Look-ahead horizon fetched on each refresh (must be greater than <see cref="RefreshEvery"/>).</summary>
    public TimeSpan LookAhead { get; set; } = 90.Seconds();

    /// <summary>Maximum interval between checks when <see cref="NextDue"/> reports an empty queue.</summary>
    public TimeSpan MaxIdleCheck { get; set; } = 30.Seconds();

    /// <summary>Hard limit on returned rows per fetch and live buffered items, excluding active handlers.</summary>
    public int MaxBatch { get; set; } = 500;
    /// <summary>Optional combined pending, active and reserved row bound. This is not a byte limit.</summary>
    public int? Capacity { get; set; }

    public int MaxConcurrency { get; set; } = 4;

    /// <summary>
    /// Returns up to <c>limit</c> items due on or before <c>until</c>, ordered by due time.
    /// Reads only; must not claim items.
    /// </summary>
    public Func<IServiceProvider, DateTimeOffset, int, CancellationToken, Task<List<T>>>? Fetch { get; set; }

    /// <summary>Optional: returns the earliest due timestamp (<c>SELECT MIN(...)</c>) to avoid unnecessary fetches when idle.</summary>
    public Func<IServiceProvider, CancellationToken, Task<DateTimeOffset?>>? NextDue { get; set; }

    public Func<T, DateTimeOffset>? DueAt { get; set; }

    /// <summary>
    /// Deduplication key (e.g., record Id) preventing duplicate execution across overlapping fetches.
    /// Note: <see cref="IItemPollingControl.Invalidate"/> must receive the exact same CLR key type (e.g., <c>int</c> vs <c>long</c>).
    /// </summary>
    public Func<T, object>? Key { get; set; }

    /// <summary>
    /// Optional: atomically claims the item when due (e.g., conditional UPDATE).
    /// Returning <c>false</c> skips the item silently (stale or already claimed by another instance).
    /// </summary>
    public Func<IServiceProvider, T, CancellationToken, Task<bool>>? Claim { get; set; }

    public Func<IServiceProvider, T, CancellationToken, Task>? Handle { get; set; }

    /// <summary>
    /// Optional: returns an updated item after <see cref="Handle"/> (e.g., next cron occurrence).
    /// The next occurrence must be persisted by the application first. Buffering the returned item is only a hint.
    /// </summary>
    public Func<IServiceProvider, T, CancellationToken, Task<T?>>? Reschedule { get; set; }

    internal override void Validate(string name) {
        base.Validate(name);
        if(Fetch is null) throw new InvalidOperationException($"'{name}': Fetch is required.");
        if(DueAt is null) throw new InvalidOperationException($"'{name}': DueAt is required.");
        if(Key is null) throw new InvalidOperationException($"'{name}': Key is required.");
        if(Handle is null) throw new InvalidOperationException($"'{name}': Handle is required.");
        if(RefreshEvery <= TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': RefreshEvery must be greater than zero.");
        if(LookAhead <= RefreshEvery)
            throw new InvalidOperationException($"'{name}': LookAhead must be greater than RefreshEvery.");
        if(MaxIdleCheck <= TimeSpan.Zero)
            throw new InvalidOperationException($"'{name}': MaxIdleCheck must be greater than zero.");
        if(Capacity is <= 0)
            throw new InvalidOperationException($"'{name}': Capacity must be greater than zero.");
        if(MaxBatch <= 0)
            throw new InvalidOperationException($"'{name}': MaxBatch must be greater than zero.");
        if(MaxConcurrency <= 0)
            throw new InvalidOperationException($"'{name}': MaxConcurrency must be greater than zero.");
    }
}
