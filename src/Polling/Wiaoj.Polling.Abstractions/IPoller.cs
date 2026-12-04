namespace Wiaoj.Polling;

/// <summary>Poller mode contract replacing manual polling loops.</summary>
public interface IPoller {
    ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct);
}
