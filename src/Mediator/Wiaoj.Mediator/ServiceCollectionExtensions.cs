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
    /// Registers Wiaoj Mediator: handlers, processors, behaviors, exception handlers, and the mediator itself.
    /// </summary>
    /// <remarks>
    /// The callback is the only registration overload: handler descriptors must be in the
    /// collection before the provider is built, and a fluent builder cannot know when its
    /// configuration is complete. Pipelines are compiled on first resolution, after the
    /// callback has finished.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Fluent configuration delegate.</param>
    /// <returns>The service collection, for chaining.</returns>
    public static IServiceCollection AddMediator(
        this IServiceCollection services,
        Action<IMediatorBuilder> configure) {

        Preca.ThrowIfNull(services);
        Preca.ThrowIfNull(configure);

        MediatorBuilder builder = new();
        configure(builder);

        MediatorRegistration.Apply(services, builder);

        // Built on first resolution so startup does not compile pipelines nobody uses.
        services.TryAddSingleton(sp => MediatorRegistration.BuildRegistry(builder));

        if(builder.IsTracingEnabled)
            services.TryAddScoped<IMediator, TracingMediator>();
        else
            services.TryAddScoped<IMediator, Mediator>();

        services.TryAddScoped<ISender>(sp => sp.GetRequiredService<IMediator>());

        return services;
    }
}
