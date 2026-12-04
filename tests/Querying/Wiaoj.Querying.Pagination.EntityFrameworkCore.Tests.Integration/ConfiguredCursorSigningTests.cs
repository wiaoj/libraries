using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Querying.AspNetCore;
using Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration.Fixtures;
using Wiaoj.Security;
using Wiaoj.Security.Testing;

namespace Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class ConfiguredCursorSigningTests {
    private const string CatalogProfile = "CatalogAssets";
    private const string CatalogSection = "CursorSigning:CatalogAssets";
    private const string ExportSection = "CursorSigning:ExportAssets";
    private const string CatalogPurposeKey = "CursorSigning:CatalogAssets:Purpose";
    private const string CatalogPurpose = "catalog-assets.v1";
    private const string QueryString = "sort=-Priority&limit=2";

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("contains spaces", false)]
    [InlineData(" catalog-assets.v1", true)]
    [InlineData("contrôle", true)]
    [InlineData(null, true)]
    public async Task Invalid_or_missing_purpose_prevents_signed_host_startup(string? purpose, bool typed) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = CreateBuilder();
        if(purpose is not null) {
            builder.Configuration[CatalogPurposeKey] = purpose;
        }
        RegisterCatalog(builder, typed);
        await using WebApplication app = builder.Build();

        OptionsValidationException exception = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync(ct));
        Assert.Equal(typed ? nameof(CatalogAssetsCursor) : CatalogProfile, exception.OptionsName);
        Assert.Contains(CatalogPurposeKey, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registered_profile_without_security_deriver_prevents_host_startup(bool typed) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = CreateBuilder();
        builder.Configuration[CatalogPurposeKey] = CatalogPurpose;
        RegisterCatalog(builder, typed);
        await using WebApplication app = builder.Build();

        OptionsValidationException exception = await Assert.ThrowsAsync<OptionsValidationException>(() => app.StartAsync(ct));
        Assert.Equal(typed ? nameof(CatalogAssetsCursor) : CatalogProfile, exception.OptionsName);
        Assert.Contains("registered Wiaoj.Security deriver", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Registering_the_same_profile_twice_never_replaces_its_policy() {
        WebApplicationBuilder builder = CreateBuilder();
        IQueryingBuilder querying = builder.Services.AddQuerying();
        IConfigurationSection section = builder.Configuration.GetSection(CatalogSection);

        Assert.Same(querying, querying.AddKeysetCursorSigning<CursorContext>(CatalogProfile, section));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            querying.AddKeysetCursorSigning<CursorContext>(CatalogProfile, builder.Configuration.GetSection(ExportSection)));
        Assert.Contains(CatalogProfile, error.Message, StringComparison.Ordinal);
        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(KeysetCursorSigning));
    }

    [Fact]
    public void Registering_the_same_typed_profile_twice_never_replaces_its_policy() {
        WebApplicationBuilder builder = CreateBuilder();
        IQueryingBuilder querying = builder.Services.AddQuerying();
        IConfigurationSection section = builder.Configuration.GetSection(CatalogSection);

        Assert.Same(querying, querying.AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(section));
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            querying.AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(builder.Configuration.GetSection(ExportSection)));
        Assert.Contains(nameof(CatalogAssetsCursor), error.Message, StringComparison.Ordinal);
        Assert.Single(builder.Services, descriptor => descriptor.ServiceType == typeof(IKeysetCursorSigning<CatalogAssetsCursor>));
    }

    [Fact]
    public void Pagination_and_querying_share_typed_profile_identity_within_each_container() {
        WebApplicationBuilder first = CreateBuilder();
        WebApplicationBuilder second = CreateBuilder();
        var section = first.Configuration.GetSection(CatalogSection);
        IPaginationBuilder pagination = first.Services.AddPagination();

        Assert.Same(pagination, pagination.AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(section));
        Assert.Throws<InvalidOperationException>(() => first.Services.AddQuerying()
            .AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(section));
        IPaginationBuilder other = second.Services.AddPagination();
        Assert.Same(other, other.AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(
            second.Configuration.GetSection(CatalogSection)));
    }

    [Fact]
    public async Task Explicit_profiles_keep_scope_boundaries_and_stable_links_while_other_endpoints_stay_unsigned() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var (db, connection, _) = AssetContext.Create();
        await using var ownedConnection = connection;
        await using var ownedDb = db;
        db.Assets.AddRange(new() { Id = 17, Priority = 3 }, new() { Id = 11, Priority = 3 }, new() { Id = 5, Priority = 2 });
        await db.SaveChangesAsync(ct);

        WebApplicationBuilder builder = CreateBuilder();
        builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "CursorSigningExample.appsettings.json"),
                optional: false, reloadOnChange: false)
            .AddInMemoryCollection();
        builder.Services.AddWiaojSecurity().AddManagedProtector<CursorContext>();
        builder.Services.Replace(ServiceDescriptor.Singleton<IMasterKeyProvider, FakeMasterKeyProvider>());
        builder.Services.Replace(ServiceDescriptor.Singleton<IEncryptionKeyStore, InMemoryEncryptionKeyStore>());
        builder.Services.AddQuerying();
        builder.Services.AddPagination(pagination => {
            pagination.AddAspNetCoreDefaults();
            pagination.AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(builder.Configuration.GetSection(CatalogSection));
            pagination.AddKeysetCursorSigning<ExportAssetsCursor, CursorContext>(builder.Configuration.GetSection(ExportSection));
            pagination.AddKeysetCursorSigning<CursorContext>(nameof(CatalogAssetsCursor), builder.Configuration.GetSection(ExportSection));
        });
        KeysetAssetSchema schema = new();
        builder.Services.AddSingleton(schema);
        await using WebApplication app = builder.Build();

        app.MapGet("/catalog", (IKeysetCursorSigning<CatalogAssetsCursor> signing, Query<Asset> query, CursorParameters page, CancellationToken requestCt) =>
            db.Assets.AsNoTracking().ToCursorResultAsync(query.Value, schema, page, signing.Policy, requestCt))
            .WithQueryValidation<Asset, KeysetAssetSchema>(options => options.IgnoreParameters(PaginationParameters.All))
            .WithPagination();
        app.MapGet("/export", (IKeysetCursorSigning<ExportAssetsCursor> signing, Query<Asset> query, CursorParameters page, CancellationToken requestCt) =>
            db.Assets.AsNoTracking().ToCursorResultAsync(query.Value, schema, page, signing.Policy, requestCt))
            .WithQueryValidation<Asset, KeysetAssetSchema>(options => options.IgnoreParameters(PaginationParameters.All))
            .WithPagination();
        app.MapGet("/unsigned", (Query<Asset> query, CursorParameters page, CancellationToken requestCt) =>
            db.Assets.AsNoTracking().ToCursorResultAsync(query.Value, schema, page, requestCt))
            .WithQueryValidation<Asset, KeysetAssetSchema>(options => options.IgnoreParameters(PaginationParameters.All))
            .WithPagination();
        await app.StartAsync(ct);

        KeysetCursorSigning expected = KeysetCursorSigning.FromSecurity(CatalogPurpose,
            app.Services.GetRequiredService<ISubkeyDeriver<CursorContext>>());
        QueryRequest query = QueryRequest.Parse("sort=-Priority");
        CursorRequest firstPage = new(CursorToken.Empty, 2);
        CursorResult<AssetSummary> expectedCatalog = await db.Assets.AsNoTracking().ToCursorResultAsync(query, schema, firstPage, expected, ct);
        CursorResult<AssetSummary> expectedUnsigned = await db.Assets.AsNoTracking().ToCursorResultAsync(query, schema, firstPage, ct);

        // Change configuration before the keyed singleton is used by its first request.
        app.Configuration[CatalogPurposeKey] = "different-catalog-scope";
        ((IConfigurationRoot)app.Configuration).Reload();
        Assert.Equal("different-catalog-scope", app.Configuration[CatalogPurposeKey]);

        Assert.NotSame(app.Services.GetRequiredService<IKeysetCursorSigning<CatalogAssetsCursor>>().Policy,
            app.Services.GetRequiredKeyedService<KeysetCursorSigning>(nameof(CatalogAssetsCursor)));

        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage catalog = await client.GetAsync($"/catalog?{QueryString}", ct);
        using HttpResponseMessage export = await client.GetAsync($"/export?{QueryString}", ct);
        using HttpResponseMessage unsigned = await client.GetAsync($"/unsigned?{QueryString}", ct);
        string catalogLink = NextLink(catalog);
        string catalogCursor = CursorFromLink(catalogLink);
        string exportCursor = CursorFromLink(NextLink(export));
        string unsignedCursor = CursorFromLink(NextLink(unsigned));
        Assert.Equal(expectedCatalog.Metadata.EndCursor.Value, catalogCursor);
        Assert.Equal(expectedUnsigned.Metadata.EndCursor.Value, unsignedCursor);
        Assert.NotEqual(catalogCursor, exportCursor);
        Assert.NotEqual(catalogCursor, unsignedCursor);

        using HttpRequestMessage conditional = new(HttpMethod.Get, $"/catalog?{QueryString}");
        conditional.Headers.IfNoneMatch.Add(Assert.IsType<System.Net.Http.Headers.EntityTagHeaderValue>(catalog.Headers.ETag));
        using HttpResponseMessage unchanged = await client.SendAsync(conditional, ct);
        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Equal(catalog.Headers.ETag, unchanged.Headers.ETag);
        Assert.Equal(catalogLink, Assert.Single(unchanged.Headers.GetValues("Link")));

        using HttpResponseMessage next = await client.GetAsync($"/catalog?{QueryString}&cursor={catalogCursor}", ct);
        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
        foreach(string refused in new[] { exportCursor, unsignedCursor }) {
            using HttpResponseMessage response = await client.GetAsync($"/catalog?{QueryString}&cursor={refused}", ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    private static void RegisterCatalog(WebApplicationBuilder builder, bool typed) {
        IConfigurationSection section = builder.Configuration.GetSection(CatalogSection);
        IQueryingBuilder querying = builder.Services.AddQuerying();
        if(typed) {
            querying.AddKeysetCursorSigning<CatalogAssetsCursor, CursorContext>(section);
        }
        else {
            querying.AddKeysetCursorSigning<CursorContext>(CatalogProfile, section);
        }
    }

    private static WebApplicationBuilder CreateBuilder() {
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        return builder;
    }

    private static string NextLink(HttpResponseMessage response) {
        response.EnsureSuccessStatusCode();
        return Assert.Single(response.Headers.GetValues("Link"));
    }

    private static string CursorFromLink(string link) {
        Assert.Contains("rel=\"next\"", link, StringComparison.Ordinal);
        Uri url = new(link[1..link.IndexOf('>')], UriKind.RelativeOrAbsolute);
        string query = url.IsAbsoluteUri ? url.Query : url.OriginalString[url.OriginalString.IndexOf('?')..];
        return QueryHelpers.ParseQuery(query)["cursor"].ToString();
    }

    private sealed class CatalogAssetsCursor;
    private sealed class ExportAssetsCursor;
    private sealed class CursorContext : ISecretContext;
}
