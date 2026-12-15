namespace Wiaoj.Webhooks;

/// <summary>Registers host-controlled OAuth profiles and outbound endpoint bindings.</summary>
public interface IWebhookOAuthBuilder {
    /// <summary>Adds a trusted profile for one tenant, issuer, recipient origin and grant.</summary>
    /// <param name="profile">The profile to register.</param>
    /// <exception cref="ArgumentNullException">The profile is null.</exception>
    void AddProfile(WebhookOAuthProfile profile);

    /// <summary>Binds a globally unique endpoint identifier to a named profile.</summary>
    /// <remarks>An unknown profile fails closed at delivery time.</remarks>
    /// <param name="endpoint">The outbound webhook endpoint identifier.</param>
    /// <param name="profile">The case-sensitive profile name.</param>
    /// <exception cref="ArgumentException">The endpoint or profile name is empty.</exception>
    void BindEndpoint(WebhookEndpointId endpoint, string profile);
}
