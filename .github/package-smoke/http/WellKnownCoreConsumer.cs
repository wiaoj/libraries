using Microsoft.Extensions.DependencyInjection;
using Wiaoj.WellKnown;

ServiceCollection services = new();
IWellKnownBuilder builder = services.AddWellKnown();
if (services.Count != 0 || !ReferenceEquals(builder.Services, services))
    return 1;

Uri document = ProtectedResourceMetadataUri.For("https://api.example.test/catalog");
return document.AbsoluteUri == "https://api.example.test/.well-known/oauth-protected-resource/catalog" ? 0 : 1;
