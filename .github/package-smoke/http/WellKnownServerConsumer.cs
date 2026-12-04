using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Wiaoj.Http;
using Wiaoj.WellKnown;

const string resourceUrl = "https://api.example.test";
const string namedUrl = resourceUrl + "/catalog";
var host = WebApplication.CreateBuilder();
host.WebHost.UseUrls("http://127.0.0.1:0");
host.Services.AddWellKnown(builder => builder
    .AddOAuthProtectedResource(options => options.Resource = resourceUrl)
    .AddOAuthProtectedResource("catalog", options => options.Resource = namedUrl)
    .AddProtectedResourceScopes("assets:read")
    .AddProtectedResourceScopes("catalog", ["catalog:read"])
    .AddOAuthAuthorizationServer(options => ConfigureIssuer(options, resourceUrl))
    .AddOAuthAuthorizationServer("tenant", options => ConfigureIssuer(options, resourceUrl + "/tenant"))
    .AddSecurityTxt(options => {
        options.Contact.Add("mailto:security@example.test");
        options.Expires = DateTimeOffset.UtcNow.AddDays(30);
    }));

await using WebApplication app = host.Build();
app.MapOAuthProtectedResource();
app.MapOAuthAuthorizationServer();
app.MapSecurityTxt();
using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
await app.StartAsync(timeout.Token);
using HttpClient http = new(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()) };
var resource = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource", timeout.Token);
var catalog = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-protected-resource/catalog", timeout.Token);
var issuer = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server", timeout.Token);
var tenant = await http.GetFromJsonAsync<JsonElement>("/.well-known/oauth-authorization-server/tenant", timeout.Token);
if (resource.GetProperty("resource").GetString() != resourceUrl ||
    catalog.GetProperty("resource").GetString() != namedUrl ||
    resource.GetProperty("scopes_supported")[0].GetString() != "assets:read" ||
    catalog.GetProperty("scopes_supported")[0].GetString() != "catalog:read" ||
    issuer.GetProperty("issuer").GetString() != resourceUrl ||
    tenant.GetProperty("issuer").GetString() != resourceUrl + "/tenant" ||
    !(await http.GetStringAsync("/.well-known/security.txt", timeout.Token)).Contains("Contact: mailto:security@example.test", StringComparison.Ordinal))
    return 1;

const string metadataUrl = "https://api.example.test/metadata";
StringValues edited = ProtectedResourceChallenge.AddParameter(
    "Basic realm=\"staff, tools\", DPoP algs=ES256", new Uri(metadataUrl), "DPoP");
if (!AuthenticationChallenges.TryParse(edited.Select(value => value ?? string.Empty), out IReadOnlyList<AuthenticationChallenge>? parsed))
    return 1;

return parsed.Count == 2 && parsed[0].Scheme == "Basic" &&
    parsed[1].Parameters.Any(parameter => parameter.Name == "resource_metadata" && parameter.Value == metadataUrl)
    ? 0 : 1;

static void ConfigureIssuer(OAuthAuthorizationServerOptions options, string issuer)
{
    options.Issuer = issuer;
    options.TokenEndpoint = issuer + "/connect/token";
    options.AuthorizationEndpoint = issuer + "/connect/authorize";
    options.GrantTypesSupported.Add("authorization_code");
    options.ResponseTypesSupported.Add("code");
}
