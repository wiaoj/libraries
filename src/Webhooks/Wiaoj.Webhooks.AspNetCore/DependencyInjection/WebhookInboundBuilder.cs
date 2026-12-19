using Wiaoj.Webhooks.AspNetCore;
using Wiaoj.Webhooks.AspNetCore.DependencyInjection;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>
/// Compatibility builder for registering named inbound webhook policies.
/// </summary>
public sealed class WebhookInboundBuilder {
    private readonly IWebhookInboundBuilder _inner;

    /// <summary>Gets the underlying service collection.</summary>
    public IServiceCollection Services => this._inner.Services;

    /// <summary>Initializes a new builder instance.</summary>
    public WebhookInboundBuilder(IServiceCollection services)
        : this(new WebhookInboundRegistrationBuilder(services)) { }

    internal WebhookInboundBuilder(IWebhookInboundBuilder inner) {
        this._inner = inner;
    }

    /// <summary>Adds or configures a named inbound webhook policy.</summary>
    public WebhookInboundBuilder AddPolicy(string name, Action<WebhookReceiverPolicy> configure) {
        this._inner.AddPolicy(name, configure);
        return this;
    }
}
