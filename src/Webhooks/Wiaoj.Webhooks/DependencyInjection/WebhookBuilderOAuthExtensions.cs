using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Webhooks.Internal;

namespace Wiaoj.Webhooks;

// Incubating #506 until a receiver contract validates the proposed public shape.
internal static class WebhookBuilderOAuthExtensions {
    internal static IWebhookBuilder UseOAuthClientCredentials(this IWebhookBuilder builder,
        Action<WebhookOAuthBuilder> configure) {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);
        WebhookOAuthBuilder oauth = new();
        configure(oauth);
        WebhookOAuth.Register(builder.Services);
        oauth.Register(builder.Services);
        return builder;
    }
}

// Only exposes outbound profile data and bindings to the configuration callback.
internal sealed class WebhookOAuthBuilder {
    private readonly List<OAuthBinding> _bindings = [];
    private readonly List<OAuthProfile> _profiles = [];

    internal void BindEndpoint(WebhookEndpointId endpoint, string profile) {
        ArgumentException.ThrowIfNullOrWhiteSpace(profile);
        this._bindings.Add(new(endpoint, profile));
    }

    internal void AddProfile(OAuthProfile profile) {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(profile.Name);
        ArgumentNullException.ThrowIfNull(profile.Resolve);
        this._profiles.Add(profile);
    }

    internal void Register(IServiceCollection services) {
        foreach(OAuthProfile profile in this._profiles) services.AddSingleton(profile);
        foreach(OAuthBinding binding in this._bindings) services.AddSingleton(binding);
    }
}
