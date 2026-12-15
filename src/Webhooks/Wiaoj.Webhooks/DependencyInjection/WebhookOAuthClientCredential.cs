namespace Wiaoj.Webhooks;

/// <summary>The credential and monotonic generation returned by the host's runtime secret resolver.</summary>
public sealed class WebhookOAuthClientCredential {
    /// <summary>Creates a credential for OAuth <c>client_secret_basic</c>.</summary>
    /// <param name="clientId">The issuer client identifier.</param>
    /// <param name="clientSecret">The client secret. Do not log or persist it in webhook configuration.</param>
    /// <param name="generation">A nonnegative generation that increases whenever the credential rotates.</param>
    /// <exception cref="ArgumentException">The identifier or secret is blank.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The generation is negative.</exception>
    public WebhookOAuthClientCredential(string clientId, string clientSecret, long generation) {
        Preca.ThrowIfNullOrWhiteSpace(clientId);
        Preca.ThrowIfNullOrWhiteSpace(clientSecret);
        ArgumentOutOfRangeException.ThrowIfNegative(generation);
        this.Id = clientId;
        this.Secret = clientSecret;
        this.Generation = generation;
    }

    internal string Id { get; }
    internal string Secret { get; }
    internal long Generation { get; }
}
