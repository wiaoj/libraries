using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Preconditions;

namespace Wiaoj.Polling.Internal;

internal sealed record PollRegistration(string Name, Func<PollingContext, PollRunner> Create);

internal sealed class PollingBuilder : IPollingBuilder {
    private readonly HashSet<string> _names = [with(StringComparer.Ordinal)];

    public PollingBuilder(IServiceCollection services) {
        Services = services;
    }

    public IServiceCollection Services { get; }

    public IPollingBuilder AddPoller<TPoller>(string name, Action<PollOptions> configure)
        where TPoller : class, IPoller {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNull(configure);

        PollOptions options = Build(name, configure);
        Services.TryAddSingleton<TPoller>();
        return Register(name, c => new PollerRunner(name, options, c, sp => sp.GetRequiredService<TPoller>()));
    }

    public IPollingBuilder AddPoller(
        string name,
        Func<IServiceProvider, CancellationToken, ValueTask<PollResult>> poll,
        Action<PollOptions> configure) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNull(poll);
        Preca.ThrowIfNull(configure);

        PollOptions options = Build(name, configure);
        DelegatePoller poller = new(poll);
        return Register(name, c => new PollerRunner(name, options, c, _ => poller));
    }

    public IPollingBuilder AddItemPoller<T>(string name, Action<ItemPollOptions<T>> configure)
        where T : class {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNull(configure);

        ItemPollOptions<T> options = new();
        configure(options);
        options.Validate(name);
        return Register(name, c => new ItemPollRunner<T>(name, options, c));
    }

    private static PollOptions Build(string name, Action<PollOptions> configure) {
        PollOptions options = new();
        configure(options);
        options.Validate(name);
        return options;
    }

    private PollingBuilder Register(string name, Func<PollingContext, PollRunner> create) {
        if(!_names.Add(name))
            throw new InvalidOperationException($"Duplicate poller name: '{name}'.");
        Services.AddSingleton(new PollRegistration(name, create));
        return this;
    }
}
