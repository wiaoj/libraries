# OAuth and webhook delivery

## Internal outbound adapter (#506)

The registration types are internal, not a released host API. Before exposing
them confirm the first receiver's grant, scope, audience/resource, expiry
and rotation requirements. See WebhookOAuthTests for an executable example.

```csharp
services.AddWiaojWebhooks(w => w.UseHmacSha256Signing());
services.AddSingleton(new OAuthBinding(endpointId, "tenant-a/orders"));
services.AddSingleton(new OAuthProfile("tenant-a/orders",
    new Uri("https://issuer.example/token"), new Uri("https://receiver.example"),
    ct => vault.ResolveClientAsync("tenant-a/orders", ct),
    Scope: "orders.push", Audience: "orders"));
```

Bind globally unique endpoint IDs to immutable profiles. Use one name per tenant,
issuer, receiver origin, scope and audience/resource. The callback must resolve
credentials from a fixed vault reference, observe cancellation and increment the
generation on rotation. Never put secrets in URLs, headers, jobs or logs.

Unbound deliveries are unchanged. Bound endpoints require the HTTP pipeline,
an exact HTTPS origin and no conflicting Authorization or Host header. Preparation
runs after middleware admission, before marking dispatch started. The separate
issuer client uses client_secret_basic, client_credentials, public HTTPS only,
no redirects, proxy or cookies, a 10 s timeout and a 16 KiB response limit.
Do not add automatic retries, credential logging or redirect handlers.

One token and one shared refresh per profile. Refresh on demand at 10% remaining
lifetime (at most 30 s early). Cancellation removes only the caller. Require
Bearer and positive expires_in. Throttling, timeouts and service failures return
local transient outcomes to the bounded retry policy without receiver health or
circuit penalties. Rejected grants and malformed tokens fail permanently. Receiver
bodies are omitted. Only a 401 Bearer invalid_token evicts the matching lease
for future attempts; no automatic POST replay.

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
