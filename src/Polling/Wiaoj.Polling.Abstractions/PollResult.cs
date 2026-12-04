namespace Wiaoj.Polling;

public readonly record struct PollResult(PollKind Kind, DateTimeOffset At = default) {
    public static PollResult Busy => new(PollKind.Busy);
    public static PollResult Active => new(PollKind.Active);
    public static PollResult Idle => new(PollKind.Idle);
    public static PollResult NextAt(DateTimeOffset at) => new(PollKind.At, at);
}
