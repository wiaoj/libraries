using Wiaoj.Webhooks.AspNetCore;
using Wiaoj.Webhooks.AspNetCore.DependencyInjection;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Wiaoj.Webhooks;
#pragma warning restore IDE0130

/// <summary>Registers the configurable inbound receiver on a root webhook builder.</summary>
public static class WebhookInboundReceiverBuilderExtensions {
    /// <summary>Registers inbound receiver policies and returns the child builder.</summary>
    public static IWebhookInboundBuilder AddInboundReceiver(this IWebhookBuilder builder) {
        Preca.ThrowIfNull(builder);
        return WebhookInboundRegistrationBuilder.Register(builder.Services);
    }

    /// <summary>Configures the inbound receiver and returns the parent builder.</summary>
    public static IWebhookBuilder AddInboundReceiver(this IWebhookBuilder builder, Action<IWebhookInboundBuilder> configure) {
        Preca.ThrowIfNull(configure);
        configure(builder.AddInboundReceiver());
        return builder;
    }
}
