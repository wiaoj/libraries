# OAuth and webhook delivery

## Outbound client credentials

Configure this option on the existing webhook builder. The example and external
consumer fixture use the public API; the HTTP transport and token cache remain
internal. This implementation supports client_secret_basic only. It does not
discover endpoints or implement client_secret_post, private_key_jwt, mutual-TLS
client authentication, delegated flows or claim mapping. Tests exercise a
synthetic issuer and receiver, not a production provider.

```csharp
services.AddWiaojWebhooks(w => w.UseHmacSha256Signing()
    .UseOAuthClientCredentials((IWebhookOAuthBuilder oauth) => {
        oauth.AddProfile(new("tenant-a/orders",
            new Uri("https://issuer.example/token"), new Uri("https://receiver.example"),
            ct => vault.ResolveClientAsync("tenant-a/orders", ct)) {
                Scope = "orders.push", Audience = "orders"
            });
        oauth.BindEndpoint(endpointId, "tenant-a/orders");
    }));
```

Call UseOAuthClientCredentials on the existing Webhook builder. It registers
the internal provider and its separate issuer HTTP client automatically; no
additional consumer-side service registration is required. Leaving the call
out does not install either OAuth service.

Bind globally unique endpoint IDs to immutable profiles. Use one name per tenant,
issuer, receiver origin, scope and audience/resource. The callback must resolve
credentials from a fixed vault reference, observe cancellation and increment the
generation on rotation. Never put secrets in URLs, headers, jobs or logs.

Unbound deliveries are unchanged. Bound endpoints require the HTTP pipeline,
an exact HTTPS origin and no conflicting Authorization or Host header. Preparation
runs after middleware admission, before marking dispatch started. The same preparation stage runs for every delivery; unbound endpoints return an explicit no-credential result. Only the HTTP request gets the prepared authorization, not the signing middleware or delivery context. The separate
issuer client uses client_secret_basic, client_credentials, public HTTPS only,
no redirects, proxy or cookies, a 10 s timeout and a 16 KiB response limit.
Do not add automatic retries, credential logging or redirect handlers.

One token and one shared refresh per profile. Refresh on demand at 10% remaining
lifetime (at most 30 s early). Cache hits do not call the vault. A shared credential
check occurs after at most 30 seconds or when token refresh is due, whichever
comes first. Rotation/revocation in the vault can take up to that window to be
observed (already-dispatched requests cannot be recalled). An outage inside the
valid cached window does not interrupt delivery; once due, a failed check defers
delivery without serving stale credentials. One cancelled waiter does not cancel
another. Require Bearer and positive expires_in. If the issuer supplies scope,
every explicitly requested scope must be present; an omitted scope follows RFC
6749's unchanged-scope convention (confirm this with the real issuer). Throttling, timeouts and service failures return
local transient outcomes to the bounded retry policy without receiver health or
circuit penalties. Rejected grants and malformed tokens fail permanently. Receiver
bodies are omitted. Only a 401 Bearer invalid_token evicts the matching lease
for future attempts; no automatic POST replay. Status 401 remains a permanent
receiver rejection under the existing health policy; review whether to treat
invalid_token differently when integrating a real receiver.

## Inbound ASP.NET Core

```csharp
builder.Services.AddAuthentication("Bearer").AddJwtBearer(o => {
    o.Authority = "https://issuer.example";
    o.Audience = "orders";
});
builder.Services.AddAuthorizationBuilder().AddPolicy("sender", p =>
    p.RequireAuthenticatedUser().RequireClaim("scope", "orders.push"));

app.UseAuthentication();
app.UseAuthorization();
app.MapWebhook("/hooks/orders").UsePolicy("signed-orders")
    .On<Order>("order.created", HandleOrder)
    .RequireAuthorization("sender");
```

Register the signed receiver policy with its signing secret and event discriminator
as usual. Adapt the scope check to the issuer's claims (here, one per claim).
Bearer authentication does not replace signatures or replay protection.
