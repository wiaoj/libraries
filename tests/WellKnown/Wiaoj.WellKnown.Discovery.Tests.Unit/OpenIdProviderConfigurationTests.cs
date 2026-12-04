using System.Net;
using System.Text;
using System.Text.Json;
using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown.Discovery.Tests.Unit;

public sealed class OpenIdProviderConfigurationTests {
    private const string Issuer = "https://issuer.example.test";
    private const string OpenIdUrl = Issuer + "/.well-known/openid-configuration";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("", "/.well-known/openid-configuration")]
    [InlineData("/tenant", "/tenant/.well-known/openid-configuration")]
    [InlineData("/tenant/", "/tenant/.well-known/openid-configuration")]
    public async Task Uses_the_OIDC_suffix_and_preserves_the_exact_issuer(string issuerPath, string discoveryPath) {
        string issuer = Issuer + issuerPath;
        string url = Issuer + discoveryPath;
        using FakeMetadataServer server = new FakeMetadataServer().Json(url, JsonSerializer.Serialize(Valid(issuer)));
        using HttpClient http = new(server);
        OAuthDiscoveryClient client = new(http);

        OpenIdProviderConfigurationDocument config = await client.GetOpenIdProviderConfigurationAsync(issuer, Ct);

        Assert.Equal(issuer, config.Issuer);
        Assert.Equal(url, config.Source.AbsoluteUri);
        Assert.Equal(Issuer + "/keys", config.JwksUri);
        Assert.Equal(["code"], config.ResponseTypesSupported);
        Assert.Equal(["authorization_code", "implicit"], config.GrantTypesSupported);
        Assert.Equal(["public"], config.SubjectTypesSupported);
        Assert.Equal(["RS256"], config.IdTokenSigningAlgValuesSupported);
        Assert.Equal("provider-extension", config.Json.GetProperty("custom_metadata").GetString());
        Assert.Equal(1, server.Hits(url));
        Assert.Equal(1, server.TotalHits);
    }

    [Fact]
    public async Task Concurrent_exact_issuers_with_the_same_discovery_url_have_independent_validation() {
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        using FakeMetadataServer server = new FakeMetadataServer().RouteAsync(OpenIdUrl, async _ => {
            (Interlocked.Increment(ref count) == 1 ? firstStarted : secondStarted).TrySetResult();
            await release.Task.WaitAsync(Ct);
            HttpResponseMessage response = new(HttpStatusCode.OK) {
                Content = new StringContent(JsonSerializer.Serialize(Valid(Issuer)), Encoding.UTF8, "application/json")
            };
            response.Headers.CacheControl = new() { MaxAge = TimeSpan.FromMinutes(5) };
            return response;
        });
        using HttpClient http = new(server);
        OAuthDiscoveryClient client = new(http);

        Task<OpenIdProviderConfigurationDocument> wrong = client.GetOpenIdProviderConfigurationAsync(Issuer + "/", Ct);
        Task<OpenIdProviderConfigurationDocument> right;
        try {
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            right = client.GetOpenIdProviderConfigurationAsync(Issuer, Ct);
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }
        finally {
            release.TrySetResult();
        }

        OAuthDiscoveryException mismatch = await Assert.ThrowsAsync<OAuthDiscoveryException>(() => wrong);
        Assert.Equal(OAuthDiscoveryFailure.IdentifierMismatch, mismatch.Failure);
        OpenIdProviderConfigurationDocument match = await right;
        Assert.Equal(Issuer, match.Issuer);
        Assert.Same(match, await client.GetOpenIdProviderConfigurationAsync(Issuer, Ct));
        Assert.Equal(2, server.Hits(OpenIdUrl));
    }

    [Theory]
    [InlineData("issuer")]
    [InlineData("authorization_endpoint")]
    [InlineData("token_endpoint")]
    [InlineData("jwks_uri")]
    [InlineData("response_types_supported")]
    [InlineData("subject_types_supported")]
    [InlineData("id_token_signing_alg_values_supported")]
    public async Task Missing_modeled_required_field_is_rejected(string field) {
        Dictionary<string, object?> body = Valid(Issuer);
        body.Remove(field);
        await AssertInvalidAsync(body, field);
    }

    [Fact]
    public async Task Rejects_invalid_known_values() {
        Dictionary<string, object?> body = Valid(Issuer);
        body["subject_types_supported"] = new[] { "unrecognized" };
        await AssertInvalidAsync(body, "subject_types_supported");

        body = Valid(Issuer);
        body["id_token_signing_alg_values_supported"] = new[] { "ES256" };
        await AssertInvalidAsync(body, "id_token_signing_alg_values_supported");

        body = Valid(Issuer);
        body["response_types_supported"] = Array.Empty<string>();
        await AssertInvalidAsync(body, "response_types_supported");

        body = Valid(Issuer);
        body["userinfo_endpoint"] = "http://issuer.example.test/userinfo";
        await AssertInvalidAsync(body, "userinfo_endpoint");

        body = Valid(Issuer);
        body["grant_types_supported"] = null;
        await AssertInvalidAsync(body, "grant_types_supported");
    }

    [Fact]
    public async Task Explicit_implicit_only_metadata_may_omit_its_token_endpoint() {
        Dictionary<string, object?> body = Valid(Issuer);
        body.Remove("token_endpoint");
        body["grant_types_supported"] = new[] { "implicit" };
        body["response_types_supported"] = new[] { "id_token token" };
        using FakeMetadataServer server = new FakeMetadataServer().Json(OpenIdUrl, JsonSerializer.Serialize(body));
        using HttpClient http = new(server);

        OpenIdProviderConfigurationDocument config = await new OAuthDiscoveryClient(http).GetOpenIdProviderConfigurationAsync(Issuer, Ct);

        Assert.Null(config.TokenEndpoint);
        Assert.Equal(["implicit"], config.GrantTypesSupported);
    }

    [Fact]
    public async Task Enforces_configured_trust_before_requesting_document() {
        using FakeMetadataServer server = new();
        using HttpClient http = new(server);
        OAuthDiscoveryClient client = new(http, new OAuthDiscoveryOptions {
            TrustedAuthorizationServers = { Issuer + "/tenant" }
        });

        OAuthDiscoveryException error = await Assert.ThrowsAsync<OAuthDiscoveryException>(() => client.GetOpenIdProviderConfigurationAsync(Issuer, Ct));

        Assert.Equal(OAuthDiscoveryFailure.UntrustedAuthorizationServer, error.Failure);
        Assert.Equal(0, server.TotalHits);
    }

    [Theory]
    [InlineData(Issuer + "?mode=example", OAuthDiscoveryFailure.InvalidUrl)]
    [InlineData(Issuer + "#section", OAuthDiscoveryFailure.InvalidUrl)]
    [InlineData("http://issuer.example.test", OAuthDiscoveryFailure.InsecureTransport)]
    public async Task Refuses_invalid_or_non_https_issuer_before_request(string issuer, OAuthDiscoveryFailure failure) {
        using FakeMetadataServer server = new();
        using HttpClient http = new(server);

        OAuthDiscoveryException error = await Assert.ThrowsAsync<OAuthDiscoveryException>(() =>
            new OAuthDiscoveryClient(http).GetOpenIdProviderConfigurationAsync(issuer, Ct));

        Assert.Equal(failure, error.Failure);
        Assert.Equal(0, server.TotalHits);
    }

    [Fact]
    public async Task Uses_shared_media_and_document_size_checks() {
        using FakeMetadataServer server = new();
        using HttpClient http = new(server);
        OAuthDiscoveryClient client = new(http, new OAuthDiscoveryOptions { MaxDocumentBytes = 16 });
        server.Route(OpenIdUrl, _ => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent("not-json", Encoding.UTF8, "text/plain")
        });

        OAuthDiscoveryException media = await Assert.ThrowsAsync<OAuthDiscoveryException>(() => client.GetOpenIdProviderConfigurationAsync(Issuer, Ct));
        Assert.Equal(OAuthDiscoveryFailure.InvalidDocument, media.Failure);

        server.Json(OpenIdUrl, JsonSerializer.Serialize(Valid(Issuer)));
        OAuthDiscoveryException size = await Assert.ThrowsAsync<OAuthDiscoveryException>(() => client.GetOpenIdProviderConfigurationAsync(Issuer, Ct));
        Assert.Equal(OAuthDiscoveryFailure.DocumentTooLarge, size.Failure);
    }

    private static async Task AssertInvalidAsync(Dictionary<string, object?> body, string field) {
        using FakeMetadataServer server = new FakeMetadataServer().Json(OpenIdUrl, JsonSerializer.Serialize(body));
        using HttpClient http = new(server);

        OAuthDiscoveryException error = await Assert.ThrowsAsync<OAuthDiscoveryException>(() =>
            new OAuthDiscoveryClient(http).GetOpenIdProviderConfigurationAsync(Issuer, Ct));

        Assert.Equal(OAuthDiscoveryFailure.InvalidDocument, error.Failure);
        Assert.Contains(field, error.Message, StringComparison.Ordinal);
    }

    private static Dictionary<string, object?> Valid(string issuer) => new() {
        ["issuer"] = issuer,
        ["authorization_endpoint"] = Issuer + "/authorize",
        ["token_endpoint"] = Issuer + "/token",
        ["jwks_uri"] = Issuer + "/keys",
        ["userinfo_endpoint"] = Issuer + "/userinfo",
        ["response_types_supported"] = new[] { "code" },
        ["subject_types_supported"] = new[] { "public" },
        ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
        ["custom_metadata"] = "provider-extension"
    };
}
