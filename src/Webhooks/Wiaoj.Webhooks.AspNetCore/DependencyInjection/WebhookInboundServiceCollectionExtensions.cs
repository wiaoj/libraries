using Microsoft.Extensions.DependencyInjection.Extensions;
using Wiaoj.Webhooks;
using Wiaoj.Webhooks.AspNetCore;
using Wiaoj.Webhooks.AspNetCore.DependencyInjection;

#pragma warning disable IDE0130
namespace Microsoft.Extensions.DependencyInjection;
#pragma warning restore IDE0130

/// <summary>
/// Extension methods for registering inbound webhook receiver policies and services in DI.
/// </summary>
public static class WebhookInboundServiceCollectionExtensions {
    /// <summary>Registers only inbound receiver policies and returns their builder.</summary>
    /// <remarks>This does not register the outbound dispatcher or require an outbound transport.</remarks>
    public static IWebhookInboundBuilder AddInboundReceiver(this IServiceCollection services) =>
        WebhookInboundRegistrationBuilder.Register(services);

    /// <summary>Configures only the inbound receiver and returns the service collection.</summary>
    public static IServiceCollection AddInboundReceiver(this IServiceCollection services, Action<IWebhookInboundBuilder> configure) {
        Preca.ThrowIfNull(configure);
        configure(services.AddInboundReceiver());
        return services;
    }

    /// <summary>
    /// Registers a class-based <see cref="IWebhookReceiverHandler{TEvent}"/> implementation in the service collection.
    /// </summary>
    public static IServiceCollection AddWebhookHandler<TEvent, THandler>(this IServiceCollection services)
        where TEvent : class, IWebhookEvent
        where THandler : class, IWebhookReceiverHandler<TEvent> {
        Preca.ThrowIfNull(services);
        services.TryAddScoped<IWebhookReceiverHandler<TEvent>, THandler>();
        return services;
    }
}