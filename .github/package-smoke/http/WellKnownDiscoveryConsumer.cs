using Microsoft.Extensions.DependencyInjection;
using Wiaoj.WellKnown;
using Wiaoj.WellKnown.Discovery;

ServiceCollection services = new();
services.AddWellKnown(builder => builder.AddDiscovery(discovery =>
    discovery.Options.Configure(options => options.MaxRedirects = 1)));
using ServiceProvider provider = services.BuildServiceProvider();
_ = provider.GetRequiredService<OAuthDiscoveryClient>();

const string metadataUrl = "https://api.example.test/metadata";
string? advertised = ResourceMetadataChallenge.Find([
    "Basic realm=\"staff, tools\"",
    $"Negotiate abc==, DPoP resource_metadata=\"{metadataUrl}\""
]);
return advertised == metadataUrl ? 0 : 1;
