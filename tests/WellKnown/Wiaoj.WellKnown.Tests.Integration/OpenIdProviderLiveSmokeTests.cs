using Wiaoj.WellKnown.Discovery;

namespace Wiaoj.WellKnown.Tests.Integration;

[Trait("Category", "LiveSmoke")]
[Trait("Feature", "WellKnown")]
public sealed class OpenIdProviderLiveSmokeTests {
    private const string GoogleSwitch = "WIAOJ_OIDC_TEST_GOOGLE";
    private const string EntraTenantVariable = "WIAOJ_OIDC_TEST_ENTRA_TENANT";

    public static bool GoogleEnabled => Environment.GetEnvironmentVariable(GoogleSwitch) == "1";
    public static bool EntraEnabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EntraTenantVariable));

    [Fact(Skip = "Set WIAOJ_OIDC_TEST_GOOGLE=1 to fetch Google's public HTTPS metadata anonymously.", SkipUnless = nameof(GoogleEnabled))]
    public Task Google_official_metadata_has_the_exact_issuer() => AssertProviderAsync("https://accounts.google.com");

    [Fact(Skip = "Set WIAOJ_OIDC_TEST_ENTRA_TENANT to a concrete tenant GUID for the public Entra v2.0 metadata.", SkipUnless = nameof(EntraEnabled))]
    public Task Entra_concrete_tenant_v2_metadata_has_the_exact_issuer() {
        Assert.True(Guid.TryParseExact(Environment.GetEnvironmentVariable(EntraTenantVariable), "D", out Guid tenant) && tenant != Guid.Empty,
            "WIAOJ_OIDC_TEST_ENTRA_TENANT must be a concrete nonzero tenant GUID, not a tenant template.");
        return AssertProviderAsync($"https://login.microsoftonline.com/{tenant:D}/v2.0");
    }

    private static async Task AssertProviderAsync(string issuer) {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using HttpClient http = new(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
        OAuthDiscoveryClient client = new(http, new OAuthDiscoveryOptions {
            AllowHttpOnLoopback = false,
            TrustedAuthorizationServers = { issuer }
        });

        OpenIdProviderConfigurationDocument metadata = await client.GetOpenIdProviderConfigurationAsync(issuer, deadline.Token);

        Assert.Equal(issuer, metadata.Issuer);
        Assert.StartsWith("https://", metadata.AuthorizationEndpoint, StringComparison.Ordinal);
        Assert.NotNull(metadata.TokenEndpoint);
        Assert.StartsWith("https://", metadata.JwksUri, StringComparison.Ordinal);
        Assert.NotEmpty(metadata.ResponseTypesSupported);
        Assert.NotEmpty(metadata.SubjectTypesSupported);
        Assert.Contains("RS256", metadata.IdTokenSigningAlgValuesSupported);
    }
}
