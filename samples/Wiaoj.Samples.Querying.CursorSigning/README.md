# Configure signed keyset cursor profiles

Use the Pagination.Signing builder extension in your ASP.NET Core host alongside the [example configuration](appsettings.json). The integration tests use the same registration and configuration; the sample is not a standalone web application.

Keep the key provider and store in the host's existing Wiaoj.Security registration. Add a dedicated Security context, then opt specific endpoints into a typed profile:

~~~csharp
using Wiaoj.Pagination.Signing;

// In the host's existing Wiaoj.Security registration, after the provider and store.
security.AddManagedProtector<AssetCursorContext>();

builder.Services.AddPagination(pagination =>
{
    pagination.AddAspNetCoreDefaults();
    pagination.AddKeysetCursorSigning<CatalogAssetsCursor, AssetCursorContext>(
        builder.Configuration.GetSection("CursorSigning:CatalogAssets"));
    pagination.AddKeysetCursorSigning<ExportAssetsCursor, AssetCursorContext>(
        builder.Configuration.GetSection("CursorSigning:ExportAssets"));
});

// Repeat this pattern on an export endpoint with IKeysetCursorSigning<ExportAssetsCursor> if it should sign too.
app.MapGet("/catalog/assets", (
    IKeysetCursorSigning<CatalogAssetsCursor> signing,
    Query<Asset> query, KeysetAssetSchema schema, CursorParameters page,
    AppDbContext db, CancellationToken ct) =>
    db.Assets.AsNoTracking()
        .Where(a => a.IsPublished) // Use the real visibility/authorization predicate.
        .ToCursorResultAsync(query.Value, schema, page, signing.Policy, ct))
    .WithQueryValidation<Asset, KeysetAssetSchema>(options => options.IgnoreParameters(PaginationParameters.All))
    .WithPagination();

// Declare in the host:
sealed class CatalogAssetsCursor;
sealed class ExportAssetsCursor;
sealed class AssetCursorContext : ISecretContext;
~~~

- **What you configure:** only the stable, non-secret purpose for each profile. Use different purposes for endpoints that should reject each other's cursors. Use one marker type per independently configured policy; distinct purposes are how applications distinguish scopes. The marker is application code, not the Security context and not a wire identifier. There are no keys, algorithms, lifetimes, format switches or size settings in the cursor section.
- **Startup:** a registered profile with a missing or invalid purpose, or without its Security deriver, stops host startup and identifies the profile. Unregistered endpoints use the unsigned paging overload only if their code explicitly calls it. A signed endpoint never falls back to unsigned cursors.
- **Changes:** configuration is validated and fixed at startup. Change a purpose with a coordinated deployment and have clients restart at the first page. Use the same profile and Security context across replicas. Security still rotates its active key live; an older key can verify its cursors until removed. The same scope, key and page produce the same cursors and ETag.

Applications that choose a profile by name at runtime can still use the separate named overload, `AddKeysetCursorSigning<TContext>(profileName, section)`, and resolve the keyed `KeysetCursorSigning` service. Ordinary endpoints do not need a DI key or `[FromKeyedServices]`.
