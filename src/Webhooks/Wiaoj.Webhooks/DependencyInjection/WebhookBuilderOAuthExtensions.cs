using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Webhooks.Internal;

namespace Wiaoj.Webhooks;

/// <summary>Configures outbound OAuth 2.0 client credentials on the webhook builder.</summary>
public static class WebhookBuilderOAuthExtensions {
    /// <summary>
    /// Enables client credentials authentication for explicitly bound endpoints. Issuer calls use
    /// <c>client_secret_basic</c> over HTTPS. Unbound endpoints retain their existing behavior.
    /// </summary>
    /// <param name="builder">The webhook builder to configure.</param>
    /// <param name="configure">The callback that registers trusted profiles and binds endpoints.</param>
    /// <returns>The same webhook builder.</returns>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    public static IWebhookBuilder UseOAuthClientCredentials(this IWebhookBuilder builder,
        Action<IWebhookOAuthBuilder> configure) {
        Preca.ThrowIfNull(builder);
        Preca.ThrowIfNull(configure);
        WebhookOAuthBuilder oauth = new();
        configure(oauth);
        WebhookOAuthRegistration.Add(builder.Services);
        oauth.Register(builder.Services);
        return builder;
    }
}
