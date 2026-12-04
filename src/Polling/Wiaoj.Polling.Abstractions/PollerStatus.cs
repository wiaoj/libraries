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
    int? InflightCount = null);
