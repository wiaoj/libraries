using System.Text.Json;
using static Wiaoj.WellKnown.Discovery.MetadataJson;

namespace Wiaoj.WellKnown.Discovery;

/// <summary>A validated subset of the OpenID Connect Discovery 1.0 provider configuration.</summary>
/// <remarks>Only returned once the issuer has been matched. The client does not fetch or validate tokens or signing keys.</remarks>
public sealed class OpenIdProviderConfigurationDocument {
    private OpenIdProviderConfigurationDocument(Uri source, JsonElement json, bool allowHttpOnLoopback) {
        this.Source = source;
        this.Json = json;
        this.Issuer = Endpoint(json, "issuer", source, required: true, allowHttpOnLoopback)!;
        if(this.Issuer.Contains('?') || this.Issuer.Contains('#')) {
            throw Invalid(source, "'issuer' cannot contain a query or fragment");
        }

        this.AuthorizationEndpoint = Endpoint(json, "authorization_endpoint", source, required: true, allowHttpOnLoopback)!;
        this.JwksUri = Endpoint(json, "jwks_uri", source, required: true, allowHttpOnLoopback)!;
        this.UserInfoEndpoint = Endpoint(json, "userinfo_endpoint", source, required: false, allowHttpOnLoopback);
        this.ResponseTypesSupported = StringList(json, "response_types_supported", source, required: true)!;
        this.SubjectTypesSupported = StringList(json, "subject_types_supported", source, required: true)!;
        this.IdTokenSigningAlgValuesSupported = StringList(json, "id_token_signing_alg_values_supported", source, required: true)!;
        this.GrantTypesSupported = StringList(json, "grant_types_supported", source, required: false) ?? ["authorization_code", "implicit"];

        if(this.SubjectTypesSupported.Any(static subject => subject is not ("public" or "pairwise"))) {
            throw Invalid(source, "'subject_types_supported' must use 'public' or 'pairwise'");
        }
        if(!this.IdTokenSigningAlgValuesSupported.Contains("RS256", StringComparer.Ordinal)) {
            throw Invalid(source, "'id_token_signing_alg_values_supported' must include RS256");
        }

        bool implicitOnly = this.GrantTypesSupported.All(static grant => grant == "implicit")
            && this.ResponseTypesSupported.All(static response => response is "id_token" or "id_token token" or "token id_token");
        this.TokenEndpoint = Endpoint(json, "token_endpoint", source, required: !implicitOnly, allowHttpOnLoopback);
    }

    /// <summary>Gets the discovery URL derived from the issuer.</summary>
    public Uri Source { get; }

    /// <summary>Gets the whole JSON object, including fields this type does not model or validate.</summary>
    public JsonElement Json { get; }

    /// <summary>Gets the provider's exact issuer identifier.</summary>
    public string Issuer { get; }

    /// <summary>Gets the authorization endpoint.</summary>
    public string AuthorizationEndpoint { get; }

    /// <summary>Gets the token endpoint; it may be absent for an implicit-only provider.</summary>
    public string? TokenEndpoint { get; }

    /// <summary>Gets the advertised JWK Set URL; this client does not fetch it.</summary>
    public string JwksUri { get; }

    /// <summary>Gets the optional UserInfo endpoint.</summary>
    public string? UserInfoEndpoint { get; }

    /// <summary>Gets the advertised response types.</summary>
    public IReadOnlyList<string> ResponseTypesSupported { get; }

    /// <summary>Gets the advertised grant types, or the discovery default when omitted.</summary>
    public IReadOnlyList<string> GrantTypesSupported { get; }

    /// <summary>Gets the advertised subject identifier types.</summary>
    public IReadOnlyList<string> SubjectTypesSupported { get; }

    /// <summary>Gets the advertised ID token signing algorithms, not a recommendation or trust decision.</summary>
    public IReadOnlyList<string> IdTokenSigningAlgValuesSupported { get; }

    internal static OpenIdProviderConfigurationDocument Parse(Uri source, JsonElement json, bool allowHttpOnLoopback)
        => new(source, json, allowHttpOnLoopback);

    private static string? Endpoint(JsonElement json, string name, Uri source, bool required, bool allowHttpOnLoopback) {
        string? value = OptionalString(json, name, source);
        if(value is null && !required && !json.TryGetProperty(name, out _)) {
            return null;
        }

        if(value is null || value.AsSpan().Trim().Length != value.Length || !Uri.TryCreate(value, UriKind.Absolute, out Uri? endpoint)
            || endpoint.Host.Length == 0 || endpoint.UserInfo.Length != 0 || value.Contains('#')
            || !(endpoint.Scheme == Uri.UriSchemeHttps
                || (allowHttpOnLoopback && endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback))) {
            throw Invalid(source, $"'{name}' must be an absolute HTTPS URL without credentials or a fragment");
        }

        return value;
    }

    private static IReadOnlyList<string>? StringList(JsonElement json, string name, Uri source, bool required) {
        IReadOnlyList<string>? values = OptionalStrings(json, name, source);
        if(values is null && !required && !json.TryGetProperty(name, out _)) {
            return null;
        }

        if(values is null || values.Count == 0 || values.Any(string.IsNullOrWhiteSpace)) {
            throw Invalid(source, $"'{name}' must be a nonempty array of nonempty strings");
        }

        return Array.AsReadOnly(values.ToArray());
    }

    private static OAuthDiscoveryException Invalid(Uri source, string problem) => new(
        OAuthDiscoveryFailure.InvalidDocument, $"The OpenID configuration at '{source}' is invalid: {problem}.");
}
