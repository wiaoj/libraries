# Configure signed keyset cursor profiles

Use the Querying EF integration's builder extension in your ASP.NET Core host alongside the [example configuration](appsettings.json). The integration tests use the same registration and configuration; the sample is not a standalone web application.

Keep the key provider and store in the host's existing Wiaoj.Security registration. Add a dedicated Security context, then opt specific endpoints into a named profile:

~~~csharp
// In the host's existing Wiaoj.Security registration, after the provider and store.
security.AddManagedProtector<AssetCursorContext>();

builder.Services.AddQuerying(querying => querying
    .AddKeysetCursorSigning<AssetCursorContext>("CatalogAssets",
        builder.Configuration.GetSection("CursorSigning:CatalogAssets"))
    .AddKeysetCursorSigning<AssetCursorContext>("ExportAssets",
        builder.Configuration.GetSection("CursorSigning:ExportAssets")));

// Repeat this pattern on an export endpoint with "ExportAssets" if it should sign too.
app.MapGet("/catalog/assets", (
    [FromKeyedServices("CatalogAssets")] KeysetCursorSigning signing,
    Query<Asset> query, KeysetAssetSchema schema, CursorParameters page,
    AppDbContext db, CancellationToken ct) =>
    db.Assets.AsNoTracking()
        .Where(a => a.IsPublished) // Use the real visibility/authorization predicate.
        .ToCursorResultAsync(query.Value, schema, page, signing, ct))
    .WithQueryValidation<Asset, KeysetAssetSchema>(options => options.IgnoreParameters(PaginationParameters.All))
    .WithPagination();

// Declare in the host:
sealed class AssetCursorContext : ISecretContext;
~~~

- **What you configure:** only the stable, non-secret purpose for each profile. Use different purposes for endpoints that should reject each other's cursors. Use a unique profile name for each service registration; distinct purposes are how applications distinguish scopes. There are no keys, algorithms, lifetimes, format switches or size settings in the cursor section.
- **Startup:** a registered profile with a missing or invalid purpose, or without its Security deriver, stops host startup and identifies the profile. Unregistered endpoints use the unsigned paging overload only if their code explicitly calls it. A signed endpoint never falls back to unsigned cursors.
- **Changes:** configuration is validated and fixed at startup. Change a purpose with a coordinated deployment and have clients restart at the first page. Use the same profile and Security context across replicas. Security still rotates its active key live; an older key can verify its cursors until removed. The same scope, key and page produce the same cursors and ETag.
