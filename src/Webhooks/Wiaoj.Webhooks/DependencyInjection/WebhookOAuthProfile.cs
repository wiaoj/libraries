namespace Wiaoj.Webhooks;

/// <summary>Trusted issuer, recipient origin and grant settings for outbound client credentials.</summary>
public sealed class WebhookOAuthProfile {
    /// <summary>Creates an immutable profile for a single credential source and recipient origin.</summary>
    /// <param name="name">A unique, case-sensitive profile name.</param>
    /// <param name="tokenEndpoint">The configured HTTPS token endpoint. No discovery is performed.</param>
    /// <param name="receiverOrigin">The HTTPS scheme, host and optional port that may receive the token.</param>
    /// <param name="resolveCredentials">Resolves current credentials at runtime. Observe the supplied cancellation token.</param>
    /// <exception cref="ArgumentNullException">A required argument is null.</exception>
    /// <exception cref="ArgumentException">The name is blank or an endpoint violates the HTTPS/origin constraints.</exception>
    public WebhookOAuthProfile(string name, Uri tokenEndpoint, Uri receiverOrigin,
        Func<CancellationToken, ValueTask<WebhookOAuthClientCredential>> resolveCredentials) {
        Preca.ThrowIfNullOrWhiteSpace(name);
        Preca.ThrowIfNull(tokenEndpoint);
        Preca.ThrowIfNull(receiverOrigin);
        Preca.ThrowIfNull(resolveCredentials);
        if(!IsSecure(tokenEndpoint))
            throw new ArgumentException("The token endpoint must be absolute HTTPS without user info or fragment.", nameof(tokenEndpoint));
        if(!IsSecure(receiverOrigin) || receiverOrigin.PathAndQuery != "/")
            throw new ArgumentException("The receiver origin must be absolute HTTPS with no path, query, user info or fragment.", nameof(receiverOrigin));

        this.Name = name;
        this.Issuer = tokenEndpoint;
        this.Origin = receiverOrigin;
        this.Resolve = resolveCredentials;
    }

    /// <summary>Gets the case-sensitive profile name.</summary>
    public string Name { get; }

    /// <summary>Gets the optional space-separated, case-sensitive OAuth scope names.</summary>
    public string? Scope { get; init; }

    /// <summary>Gets the optional provider-specific <c>audience</c> token request parameter.</summary>
    public string? Audience { get; init; }

    /// <summary>Gets the optional <c>resource</c> token request parameter.</summary>
    public string? Resource { get; init; }

    internal Uri Issuer { get; }
    internal Uri Origin { get; }
    internal Func<CancellationToken, ValueTask<WebhookOAuthClientCredential>> Resolve { get; }

    private static bool IsSecure(Uri uri) =>
        uri is { IsAbsoluteUri: true, Scheme: "https", UserInfo: "", Fragment: "", Host.Length: > 0 };
}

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
