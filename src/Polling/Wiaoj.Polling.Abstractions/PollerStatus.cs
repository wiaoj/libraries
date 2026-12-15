namespace Wiaoj.Polling;

public sealed record PollerStatus(
    string Name,
    PollerState State,
    bool IsLeader,
    bool IsPaused,
    DateTimeOffset? LastTickStartedAt,
    DateTimeOffset? LastTickSucceededAt,
    DateTimeOffset? NextWakeAt,
    PollKind? LastResultKind,
    int ConsecutiveErrors,
    string? LastError) {
    public ItemPollStatus? Items { get; init; }
    public ItemAdmissionStatus? Admission { get; init; }
}

/// <summary>Logical pending and running work in an item poller.</summary>
public sealed record ItemPollStatus(int PendingCount, int InflightCount);

public sealed record ItemAdmissionStatus(int Pending, int Inflight, int Reserved, int LastFetchLimit,
    long DeferredPolls, TimeSpan OldestPendingAge, int HeapEntries);
