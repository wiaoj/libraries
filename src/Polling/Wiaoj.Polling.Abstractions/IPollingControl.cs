namespace Wiaoj.Polling;

public interface IPollingControl {
    /// <summary>Wakes the poller immediately (in item mode, also forces a window refresh).</summary>
    void Wake(string name);

    /// <summary>Ensures the poller wakes up no later than <paramref name="at"/>.</summary>
    void WakeAt(string name, DateTimeOffset at);

    /// <summary>Pauses the poller; active ticks/items finish, and no new ticks start until resumed.</summary>
    void Pause(string name);

    /// <summary>Resumes a paused poller immediately.</summary>
    void Resume(string name);

    /// <summary>Returns the current status of the specified poller.</summary>
    PollerStatus GetStatus(string name);

    /// <summary>Returns the current statuses of all registered pollers.</summary>
    IReadOnlyCollection<PollerStatus> GetStatuses();
}
