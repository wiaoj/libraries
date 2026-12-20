using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Mediator;
using Wiaoj.Mediator.Internal;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Extension methods for registering Wiaoj Mediator services.
/// </summary>
public static class ServiceCollectionExtensions {

    /// <summary>
    /// Registers Wiaoj Mediator infrastructure and returns a builder for handlers,
    /// processors, behaviors, lifetime and diagnostics.
    /// </summary>
    /// <remarks>
    /// The returned builder stays attached to <paramref name="services"/>: calls made after
    /// this method returns still register services. Pipelines are compiled when the
    /// mediator is first resolved, so the whole configuration is observed.
    /// Calling this again returns the same builder for the same service collection.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <returns>The mediator builder.</returns>
    public static IMediatorBuilder AddMediator(this IServiceCollection services) {
        Preca.ThrowIfNull(services);

        if(services.FirstOrDefault(x => x.ServiceType == typeof(IMediatorBuilder))?.ImplementationInstance is MediatorBuilder existing)
            return existing;

        MediatorBuilder builder = new(services);
        services.AddSingleton<IMediatorBuilder>(builder);

        // Built on first resolution so behaviors and handlers added after AddMediator
        // returned are part of the compiled pipelines.
        services.TryAddSingleton(sp => MediatorRegistration.BuildRegistry(builder));

        // Chosen on resolution so WithOpenTelemetry() works from either overload,
        // including after the fluent call.
        services.TryAddScoped<IMediator>(sp => builder.IsTracingEnabled
            ? new TracingMediator(sp, sp.GetRequiredService<HandlerRegistry>())
            : new Mediator(sp, sp.GetRequiredService<HandlerRegistry>()));

        services.TryAddScoped<ISender>(sp => sp.GetRequiredService<IMediator>());

        return builder;
    }

    /// <summary>
    /// Registers Wiaoj Mediator: handlers, processors, behaviors, exception handlers, and the mediator itself.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Fluent configuration delegate.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddMediator(
        this IServiceCollection services,
        Action<IMediatorBuilder> configure) {

        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configure);

        configure(services.AddMediator());
        return services;
    }
}
