using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Polling;

/// <summary>Configures pollers, wake sources, and leader election for <see cref="Wiaoj.Polling"/>.</summary>
public interface IPollingBuilder {
    IServiceCollection Services { get; }

    /// <summary>Poller mode (class-based). <typeparamref name="TPoller"/> is registered as a singleton.</summary>
    IPollingBuilder AddPoller<TPoller>(string name, Action<PollOptions> configure)
        where TPoller : class, IPoller;

    /// <summary>Poller mode (delegate-based). Receives a fresh scoped <see cref="IServiceProvider"/> on each tick.</summary>
    IPollingBuilder AddPoller(
        string name,
        Func<IServiceProvider, CancellationToken, ValueTask<PollResult>> poll,
        Action<PollOptions> configure);

    /// <summary>Item mode: buffers due items in memory and dispatches them when due.</summary>
    IPollingBuilder AddItemPoller<T>(string name, Action<ItemPollOptions<T>> configure)
        where T : class;
}
