using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Wiaoj.Http;
using Wiaoj.WellKnown;

const string resourceUrl = "https://api.example.test";
ServiceCollection services = new();
services.AddWellKnown(builder => builder.AddOAuthProtectedResource(options => options.Resource = resourceUrl));
using ServiceProvider provider = services.BuildServiceProvider();
if (provider.GetRequiredService<IOptions<OAuthProtectedResourceOptions>>().Value.Resource != resourceUrl)
    return 1;

const string metadataUrl = "https://api.example.test/metadata";
StringValues edited = ProtectedResourceChallenge.AddParameter(
    "Basic realm=\"staff, tools\", DPoP algs=ES256", new Uri(metadataUrl), "DPoP");
if (!AuthenticationChallenges.TryParse(edited.Select(value => value ?? string.Empty), out IReadOnlyList<AuthenticationChallenge>? parsed))
    return 1;

return parsed.Count == 2 && parsed[0].Scheme == "Basic" &&
    parsed[1].Parameters.Any(parameter => parameter.Name == "resource_metadata" && parameter.Value == metadataUrl)
    ? 0 : 1;
