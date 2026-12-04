namespace Wiaoj.Polling;

/// <summary>
/// Optional leadership initialization and cleanup hooks for singleton pollers.
/// Without leader election, these hooks run at startup and shutdown.
/// </summary>
public interface IPollerLifecycle {
    Task OnBecameLeaderAsync(IServiceProvider services, CancellationToken ct) => Task.CompletedTask;
    Task OnLostLeaderAsync(CancellationToken ct) => Task.CompletedTask;
}
