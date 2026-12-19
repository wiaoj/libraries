using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Webhooks.AspNetCore.DependencyInjection;

internal sealed class WebhookInboundRegistrationBuilder(IServiceCollection services) : IWebhookInboundBuilder {
    public IServiceCollection Services { get; } = services;

    internal static IWebhookInboundBuilder Register(IServiceCollection services) {
        Preca.ThrowIfNull(services);
        services.AddOptions<WebhookInboundOptions>();
        return new WebhookInboundRegistrationBuilder(services);
    }

    public IWebhookInboundBuilder AddPolicy(string name, Action<WebhookReceiverPolicy> configure) {
        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNull(configure);

        this.Services.Configure<WebhookInboundOptions>(options => {
            if(!options.Policies.TryGetValue(name, out WebhookReceiverPolicy? policy)) {
                policy = new WebhookReceiverPolicy { Name = name };
                options.Policies[name] = policy;
            }
            configure(policy);
        });
        return this;
    }
}
