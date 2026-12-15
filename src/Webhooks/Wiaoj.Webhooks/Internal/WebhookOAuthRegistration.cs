using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Net;

namespace Wiaoj.Webhooks.Internal;

internal static class WebhookOAuthRegistration {
    private static readonly TimeSpan IssuerTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan IssuerConnectTimeout = TimeSpan.FromSeconds(5);
    private const int MaxIssuerResponseBytes = 16 * 1024;

    internal static void Add(IServiceCollection services) {
        if(services.Any(descriptor => descriptor.ServiceType == typeof(WebhookOAuth))) return;
        services.AddSingleton<WebhookOAuth>();
        services.AddSingleton<IWebhookAuthorizationPreparation>(sp => sp.GetRequiredService<WebhookOAuth>());
        services.AddHttpClient(nameof(WebhookOAuth), client => {
            client.Timeout = IssuerTimeout;
            client.MaxResponseContentBufferSize = MaxIssuerResponseBytes;
        }).RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(sp => {
            SocketsHttpHandler handler = new() {
                UseProxy = false, UseCookies = false, AllowAutoRedirect = false,
                ConnectTimeout = IssuerConnectTimeout
            };
            handler.UseOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly,
                sp.GetService<DnsResolver>() ?? DnsResolver.System);
            return handler;
        });
    }
}
