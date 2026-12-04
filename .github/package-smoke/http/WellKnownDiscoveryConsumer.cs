using Wiaoj.WellKnown.Discovery;

const string metadataUrl = "https://api.example.test/metadata";
string? advertised = ResourceMetadataChallenge.Find([
    "Basic realm=\"staff, tools\"",
    $"Negotiate abc==, DPoP resource_metadata=\"{metadataUrl}\""
]);
return advertised == metadataUrl ? 0 : 1;
