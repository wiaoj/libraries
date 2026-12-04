# Wiaoj.WellKnown

Serves `/.well-known/*` documents for ASP.NET Core applications, and discovers them from any .NET client.

| Package | Purpose |
| --- | --- |
| **`Wiaoj.WellKnown`** | Transport-neutral metadata contracts, URI helpers and the shared builder. |
| **`Wiaoj.WellKnown.AspNetCore`** | RFC 9728 Protected Resource Metadata, RFC 8414 Authorization Server Metadata and RFC 9116 security.txt: the documents, identifiers with a path, and startup validation |
| **`Wiaoj.WellKnown.JwtBearer`** | Adds `resource_metadata` to JwtBearer's 401 challenge without dropping its error |
| **`Wiaoj.WellKnown.Discovery`** | The client: from a 401 or a resource identifier to validated resource and authorization server metadata. No ASP.NET Core dependency. |

## Compose only what the application needs

`services.AddWellKnown()` does not register a client, configure server metadata, or map routes. Add Discovery from the client package, protected-resource metadata from the server package, or both in the same host:

~~~csharp
services.AddWellKnown(wellKnown => wellKnown
    .AddDiscovery(discovery => {
        discovery.Options.Configure(options =>
            options.TrustedAuthorizationServers.Add("https://auth.example.com"));
        discovery.HttpClient.ConfigureHttpClient(http => http.Timeout = TimeSpan.FromSeconds(15));
    })
    .AddOAuthProtectedResource(resource => {
        resource.Resource = "https://api.example.com";
        resource.AuthorizationServers.Add("https://auth.example.com");
    }));

// Only server applications map their configured metadata.
app.MapOAuthProtectedResource();
~~~

Install only the feature packages you need. Discovery and ASP.NET Core hosting independently depend on the neutral `Wiaoj.WellKnown` core. Standalone Discovery does not install the server or need the ASP.NET Core runtime, and a server-only host does not install Discovery. The existing `AddOAuthDiscoveryClient(...)` and `AddOAuthProtectedResource(...)` registrations are still supported.

## How the pieces meet

```
client ──GET /v1/keys──────────────▶ API (.AspNetCore + .JwtBearer)
       ◀─401 WWW-Authenticate: Bearer resource_metadata="…/oauth-protected-resource/v1"
       ──GET resource metadata─────▶ API            → resource, authorization_servers
       ──GET /.well-known/oauth-authorization-server ▶ Vaultex (.AspNetCore)
       ◀─issuer, token_endpoint, device_authorization_endpoint
```

`Wiaoj.WellKnown.Discovery` runs the client side and checks each document before it is used.

## Moving an existing server to the split packages

An application that previously installed `Wiaoj.WellKnown` for endpoint mapping should switch that package reference to `Wiaoj.WellKnown.AspNetCore` and rebuild. Registration and mapping method signatures are unchanged, but the server assembly/package identity has moved. The neutral core ships automatically as a dependency. Discovery applications still install `Wiaoj.WellKnown.Discovery`.

## Migrating from the first version

The first version was merged in #94 and used from Verba as a local reference.

| Before | Now |
| --- | --- |
| `Resource` optional; when missing, derived from `Request.Scheme` and `Request.Host` | **Required**, validated at startup. Configure the public URL. |
| `authorization_servers` always written, even when empty | Omitted when empty, like every unset parameter |
| `bearer_methods_supported` always `["header"]` | Written only when set: `resource.BearerMethodsSupported.Add("header")` |
| Only `/.well-known/oauth-protected-resource` mapped | The path is derived from `Resource`, so a resource like `https://api.example.com/v1` is served at `…/v1` |
| `AttachProtectedResourceMetadata(url)` in the core package | Moved to `Wiaoj.WellKnown.JwtBearer` and marked obsolete. Use `AddProtectedResourceMetadataChallenge()`. |
| `AddProtectedResourceScopes("a", "b")` | Unchanged. For a named resource, pass a collection: `AddProtectedResourceScopes("admin", ["users:manage"])` |
