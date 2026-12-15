namespace Wiaoj.Webhooks.Tests.Integration;

// Deliberately compiled as an ordinary consumer assembly, with no internals visibility.
public static class OAuthConsumer {
    public static void Configure(IWebhookBuilder builder, Uri tokenEndpoint, Uri receiverOrigin,
        Func<CancellationToken, ValueTask<WebhookOAuthClientCredential>> resolveCredentials) {
        builder.UseIdempotency().UseHmacSha256Signing().UseOAuthClientCredentials((IWebhookOAuthBuilder oauth) => {
            foreach(string tenant in new[] { "a", "b" }) {
                oauth.AddProfile(new(tenant, tokenEndpoint, receiverOrigin, resolveCredentials) {
                    Scope = "push", Audience = tenant
                });
                oauth.BindEndpoint(new(tenant), tenant);
            }
            oauth.BindEndpoint(new("missing"), "missing");
        });
    }
}
