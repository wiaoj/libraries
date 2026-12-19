using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Webhooks.AspNetCore;

/// <summary>Configures named inbound webhook receiver policies.</summary>
public interface IWebhookInboundBuilder {
    /// <summary>Gets the underlying service collection.</summary>
    IServiceCollection Services { get; }

    /// <summary>Adds or configures the named receiver policy.</summary>
    IWebhookInboundBuilder AddPolicy(string name, Action<WebhookReceiverPolicy> configure);
}
