using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Preconditions;

namespace Wiaoj.Polling;

public static class ItemPollerBuilderExtensions {
    /// <summary>
    /// Registers a class-based item poller using default <see cref="ItemPollOptions{T}"/>.
    /// Optional interfaces (<see cref="IClaimsItems{T}"/>, <see cref="IReschedulesItems{T}"/>, <see cref="IHasNextDue"/>)
    /// are wired automatically when implemented.
    /// </summary>
    public static IPollingBuilder AddItemPoller<T, TPoller>(this IPollingBuilder builder, string name)
        where T : class
        where TPoller : class, IItemPoller<T> {
        Preca.ThrowIfNull(builder);
        return builder.AddItemPoller<T, TPoller>(name, static _ => { });
    }

    /// <summary>
    /// Registers a class-based item poller. Optional interfaces (<see cref="IClaimsItems{T}"/>,
    /// <see cref="IReschedulesItems{T}"/>, <see cref="IHasNextDue"/>) are wired automatically when implemented.
    /// Use <paramref name="configure"/> for scheduling and leadership options only.
    /// </summary>
    public static IPollingBuilder AddItemPoller<T, TPoller>(
        this IPollingBuilder builder,
        string name,
        Action<ItemPollOptions<T>> configure)
        where T : class
        where TPoller : class, IItemPoller<T> {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);

        builder.Services.TryAddScoped<TPoller>();

        bool claims = typeof(IClaimsItems<T>).IsAssignableFrom(typeof(TPoller));
        bool reschedules = typeof(IReschedulesItems<T>).IsAssignableFrom(typeof(TPoller));
        bool nextDue = typeof(IHasNextDue).IsAssignableFrom(typeof(TPoller));

        return builder.AddItemPoller<T>(name, o => {
            configure(o);

            o.DueAt = static item => TPoller.DueAt(item);
            o.Key = static item => TPoller.KeyOf(item);
            o.Fetch = static (sp, until, limit, ct) =>
                sp.GetRequiredService<TPoller>().FetchAsync(until, limit, ct);
            o.Handle = static (sp, item, ct) =>
                sp.GetRequiredService<TPoller>().HandleAsync(item, ct);

            if(claims)
                o.Claim = static (sp, item, ct) =>
                    ((IClaimsItems<T>)sp.GetRequiredService<TPoller>()).ClaimAsync(item, ct);

            if(reschedules)
                o.Reschedule = static (sp, item, ct) =>
                    ((IReschedulesItems<T>)sp.GetRequiredService<TPoller>()).RescheduleAsync(item, ct);

            if(nextDue)
                o.NextDue = static (sp, ct) =>
                    ((IHasNextDue)sp.GetRequiredService<TPoller>()).NextDueAsync(ct);
        });
    }
}
