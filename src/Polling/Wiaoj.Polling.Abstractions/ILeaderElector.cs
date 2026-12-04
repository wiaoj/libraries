namespace Wiaoj.Polling;

/// <summary>Distributed leader election abstraction.</summary>
public interface ILeaderElector {
    /// <summary>Returns <c>null</c> if leadership could not be acquired. Disposing the returned lease releases the lock.</summary>
    ValueTask<ILeaderLease?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct);
}
