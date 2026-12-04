namespace Wiaoj.Polling;

public enum PollerState {
    Starting,
    WaitingLeadership,
    Running,
    Sleeping,
    Paused,
    Stopped,
    Faulted
}
