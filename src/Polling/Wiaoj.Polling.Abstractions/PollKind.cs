namespace Wiaoj.Polling;

/// <summary>Outcome reported by a poller to the scheduler at the end of a poll tick.</summary>
public enum PollKind {
    /// <summary>Work was performed; run the next tick immediately.</summary>
    Busy,

    /// <summary>Work is ongoing; wait <see cref="PollOptions.ActiveInterval"/> before the next tick.</summary>
    Active,

    /// <summary>No work is available and the next due time is unknown; apply idle backoff.</summary>
    Idle,

    /// <summary>The next item is due at a specific timestamp; sleep until that time.</summary>
    At
}
