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
    string? LastError,
    int? HeapCount = null,
    int? InflightCount = null) {
    public ItemAdmissionStatus? Admission { get; init; }
}

public sealed record ItemAdmissionStatus(int Pending, int Inflight, int Reserved, int LastFetchLimit,
    long DeferredPolls, TimeSpan OldestPendingAge, int HeapEntries);
