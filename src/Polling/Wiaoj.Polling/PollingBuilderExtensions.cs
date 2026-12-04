using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Preconditions;

namespace Wiaoj.Polling;

public static class PollingBuilderExtensions {
    /// <summary>Poller mode (class-based) using default <see cref="PollOptions"/>. <typeparamref name="TPoller"/> is registered as a singleton.</summary>
    public static IPollingBuilder AddPoller<TPoller>(this IPollingBuilder builder, string name)
        where TPoller : class, IPoller {
        Preca.ThrowIfNull(builder);
        return builder.AddPoller<TPoller>(name, static _ => { });
    }

    /// <summary>Poller mode (delegate-based) using default <see cref="PollOptions"/>. Receives a fresh scoped <see cref="IServiceProvider"/> on each tick.</summary>
    public static IPollingBuilder AddPoller(
        this IPollingBuilder builder,
        string name,
        Func<IServiceProvider, CancellationToken, ValueTask<PollResult>> poll) {
        Preca.ThrowIfNull(builder);
        return builder.AddPoller(name, poll, static _ => { });
    }

    /// <summary>Poller mode (delegate-based) using default <see cref="PollOptions"/>.</summary>
    public static IPollingBuilder AddPoller(
        this IPollingBuilder builder,
        string name,
        Func<CancellationToken, ValueTask<PollResult>> poll) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(poll);
        return builder.AddPoller(name, (_, ct) => poll(ct), static _ => { });
    }

    /// <summary>Poller mode (delegate-based).</summary>
    public static IPollingBuilder AddPoller(
        this IPollingBuilder builder,
        string name,
        Func<CancellationToken, ValueTask<PollResult>> poll,
        Action<PollOptions> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(poll);
        return builder.AddPoller(name, (_, ct) => poll(ct), configure);
    }

    /// <summary>Registers a wake source that translates external events into <see cref="IPollingControl.Wake"/> calls.</summary>
    public static IPollingBuilder AddWakeSource<TSource>(this IPollingBuilder builder)
        where TSource : class, IWakeSource {
        Preca.ThrowIfNull(builder);
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IWakeSource, TSource>());
        return builder;
    }

    /// <summary>
    /// Replaces the registered <see cref="ILeaderElector"/> with <typeparamref name="TElector"/>
    /// (resolved from DI as a singleton) for distributed leader election.
    /// </summary>
    /// <typeparam name="TElector">The distributed <see cref="ILeaderElector"/> implementation type.</typeparam>
    /// <param name="builder">The polling builder.</param>
    /// <returns>The same <see cref="IPollingBuilder"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="builder"/> is <see langword="null"/>.</exception>
    public static IPollingBuilder UseLeaderElector<TElector>(this IPollingBuilder builder)
        where TElector : class, ILeaderElector {
        Preca.ThrowIfNull(builder);
        builder.Services.Replace(ServiceDescriptor.Singleton<ILeaderElector, TElector>());
        return builder;
    }

    /// <summary>
    /// Replaces the registered <see cref="ILeaderElector"/> with a pre-configured singleton instance
    /// for distributed leader election.
    /// </summary>
    /// <param name="builder">The polling builder.</param>
    /// <param name="elector">The <see cref="ILeaderElector"/> instance to register.</param>
    /// <returns>The same <see cref="IPollingBuilder"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="builder"/> or <paramref name="elector"/> is <see langword="null"/>.
    /// </exception>
    public static IPollingBuilder UseLeaderElector(this IPollingBuilder builder, ILeaderElector elector) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(elector);
        builder.Services.Replace(ServiceDescriptor.Singleton<ILeaderElector>(elector));
        return builder;
    }

    /// <summary>
    /// Replaces the registered <see cref="ILeaderElector"/> using a singleton factory that resolves
    /// dependencies from the <see cref="IServiceProvider"/>.
    /// </summary>
    /// <param name="builder">The polling builder.</param>
    /// <param name="factory">The factory delegate used to create the <see cref="ILeaderElector"/> singleton.</param>
    /// <returns>The same <see cref="IPollingBuilder"/> instance for chaining.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="builder"/> or <paramref name="factory"/> is <see langword="null"/>.
    /// </exception>
    public static IPollingBuilder UseLeaderElector(
        this IPollingBuilder builder,
        Func<IServiceProvider, ILeaderElector> factory) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(factory);
        builder.Services.Replace(ServiceDescriptor.Singleton<ILeaderElector>(factory));
        return builder;
    }
}
