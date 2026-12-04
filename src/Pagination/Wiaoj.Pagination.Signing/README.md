# Wiaoj.Pagination.Signing

Optional deterministic authentication for opaque Wiaoj Pagination cursors. This package does not depend on Entity Framework, Querying, ASP.NET Core or a particular secret store. It never encrypts payloads and is not an authorization mechanism. Do not put confidential values into cursor payloads.

```csharp
using Wiaoj.Pagination.Signing;

var policy = new KeysetCursorSigning("catalog.assets.v1", currentKey, [previousKey]);
var page = policy.BeginPage();
var cursor = page.Sign(sortKeyBytes);
if (!policy.TryVerify(cursor, out var verifiedPayload))
{
    // Treat it as an invalid cursor; never try unsigned parsing as a fallback.
}
```

A stable purpose separates endpoint/security scopes. The endpoint still owns authorization, query/sort binding, cursor serialization and validation of the authenticated bytes. Capture a page signer once per result page so every emitted cursor uses the same key version. Retain prior keys only for the configured rollout window. A signing policy has no built-in expiry; removing a key invalidates its cursors. Authentication deliberately does not alter the existing Querying v1 signed wire format.

You can also use `KeysetCursorSigning.FromSecurity` with a versioned `ISubkeyDeriver<TContext>`, or add startup-validated profiles directly to your host:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Pagination.Signing;

services.AddKeysetCursorSigning<CatalogCursorProfile, CatalogKeyContext>(
    configuration.GetSection("CursorSigning:Catalog"));
```

Register the matching Wiaoj.Security subkey deriver in the host. Configuration contains only the non-secret `Purpose`. Inject `IKeysetCursorSigning<CatalogCursorProfile>` and pass its policy explicitly; the named registration overload remains available for apps that choose profiles at runtime. The Querying EF fluent registration delegates to the same services. Do not place raw keys in configuration.
