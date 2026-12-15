using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Webhooks.Internal;

namespace Wiaoj.Webhooks;

/// <summary>Registers host-controlled profiles and outbound endpoint bindings.</summary>
internal sealed class WebhookOAuthBuilder : IWebhookOAuthBuilder {
    internal WebhookOAuthBuilder() { }

    private readonly List<OAuthBinding> _bindings = [];
    private readonly List<WebhookOAuthProfile> _profiles = [];

    /// <summary>Binds a globally unique endpoint identifier to a named profile.</summary>
    /// <remarks>An unknown profile fails closed at delivery time.</remarks>
    /// <param name="endpoint">The outbound webhook endpoint identifier.</param>
    /// <param name="profile">The case-sensitive profile name.</param>
    /// <exception cref="ArgumentException">The endpoint or profile name is empty.</exception>
    public void BindEndpoint(WebhookEndpointId endpoint, string profile) {
        Preca.ThrowIfNullOrWhiteSpace(endpoint.Value);
        Preca.ThrowIfNullOrWhiteSpace(profile);
        this._bindings.Add(new(endpoint, profile));
    }

    /// <summary>Adds a trusted profile for one tenant, issuer, recipient origin and grant.</summary>
    /// <param name="profile">The profile to register.</param>
    /// <exception cref="ArgumentNullException">The profile is null.</exception>
    public void AddProfile(WebhookOAuthProfile profile) {
        Preca.ThrowIfNull(profile);
        this._profiles.Add(profile);
    }

    internal void Register(IServiceCollection services) {
        foreach(WebhookOAuthProfile profile in this._profiles) services.AddSingleton(profile);
        foreach(OAuthBinding binding in this._bindings) services.AddSingleton(binding);
    }
}
