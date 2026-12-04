namespace Wiaoj.Polling.Internal;

internal sealed class DelegatePoller(Func<IServiceProvider, CancellationToken, ValueTask<PollResult>> poll) : IPoller {
    public ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct) {
        return poll(services, ct);
    }
}
