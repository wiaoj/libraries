namespace Wiaoj.Polling;

/// <summary>
/// Translates external notifications (message bus events, PostgreSQL LISTEN/NOTIFY, etc.)
/// into <see cref="IPollingControl.Wake"/> calls. Starts alongside the polling host.
/// </summary>
public interface IWakeSource {
    Task RunAsync(IPollingControl control, CancellationToken cancellationToken = default);
}
