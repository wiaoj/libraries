using System.Net;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Pagination;
using Wiaoj.Pagination.Signing;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Pagination.Client;
using Wiaoj.Querying.AspNetCore;
using Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration.Fixtures;

namespace Wiaoj.Querying.Pagination.EntityFrameworkCore.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class CursorPaginationHttpTests {
    [Theory]
    [InlineData("en-US", false)]
    [InlineData("tr-TR", false)]
    [InlineData("en-US", true)]
    public async Task Query_builder_filters_and_sorts_SQL_across_client_followed_cursor_links(string culture, bool signed) {
        const string name = "İzmir + A&B#";
        CancellationToken ct = TestContext.Current.CancellationToken;
        var (db, connection, recorder) = AssetContext.Create();
        await using var ownedConnection = connection;
        await using var ownedDb = db;

        db.Assets.AddRange(
            Row(11, 3), Row(3, 2), Row(17, 3), Row(6, 1), Row(4, 3),
            Row(31, 9, "different"), Row(42, 9, deleted: true), Row(5, 2));
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        recorder.Commands.Clear();

        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        KeysetAssetSchema schema = new();
        // This endpoint promises exact file-name equality, not Unicode case folding across CLR and SQLite.
        // The dotted I remains in both the query and the stored value to verify transport under either culture.
        schema.UseCaseInsensitiveText(false);
        builder.Services.AddSingleton(schema);
        await using WebApplication app = builder.Build();
        app.UsePathBase("/catalog");
        app.UseRequestLocalization(new RequestLocalizationOptions()
            .SetDefaultCulture(culture)
            .AddSupportedCultures(culture)
            .AddSupportedUICultures(culture));

        KeysetCursorSigning signing = new("test.catalog.assets", new KeysetCursorSigningKey("k1", new byte[32]));
        List<(string PathBase, string Filter, bool HasCursor, int Limit, string Culture)> incoming = [];
        app.MapGet("/assets", (HttpContext http, Query<Asset> query, CursorParameters page, KeysetAssetSchema endpointSchema, CancellationToken requestCt) => {
            incoming.Add((http.Request.PathBase.Value!, http.Request.Query["FileName[eq]"].ToString(), !page.Cursor.IsEmpty, page.Limit,
                CultureInfo.CurrentCulture.Name));
            return signed
                ? db.Assets.AsNoTracking().ToCursorResultAsync(query.Value, endpointSchema, page, signing, requestCt)
                : db.Assets.AsNoTracking().ToCursorResultAsync(query.Value, endpointSchema, page, requestCt);
        })
        .WithQueryValidation<Asset, KeysetAssetSchema>(options => options.IgnoreParameters(PaginationParameters.All))
        .WithPagination(options => options.EnableETag = signed);
        await app.StartAsync(ct);

        QueryRequest request = QueryRequest.CreateBuilder()
            .Equal("FileName", name).OrderByDescending("Priority").Build();
        Uri first = new("/catalog/assets" + request.ToQueryString() + "&limit=2", UriKind.Relative);
        using HttpClient client = app.GetTestClient();
        List<long[]> pages = [];

        await foreach(AssetCursorPage page in client.PagesAsync(first, CursorHttpJson.Default.AssetCursorPage,
            maxPages: 4, cancellationToken: ct)) {
            Assert.All(page.Items, item => Assert.Equal(name, item.FileName));
            pages.Add(page.Items.Select(item => item.Id).ToArray());
        }

        Assert.Collection(pages,
            ids => Assert.Equal([17L, 11L], ids),
            ids => Assert.Equal([4L, 5L], ids),
            ids => Assert.Equal([3L, 6L], ids));
        Assert.Equal([("/catalog", name, false, 2, culture), ("/catalog", name, true, 2, culture),
            ("/catalog", name, true, 2, culture)], incoming);
        Assert.Equal(pages.Count, recorder.Commands.Count);
        Assert.All(recorder.Commands, sql => {
            Assert.Contains("WHERE", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("LIMIT", sql, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("StoragePath", sql, StringComparison.OrdinalIgnoreCase);
        });

        // A structurally recognizable v1 token must be rejected, rather than restart or seek using v2 ordering.
        CursorToken legacy = CursorToken.FromBytes([1, 0, 0, 0, 0, 0, 0, 0, 0, 1]);
        using HttpResponseMessage rejected = await client.GetAsync(new Uri(first + "&cursor=" + legacy.Value, UriKind.Relative), ct);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("request the first page again", await rejected.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
        Assert.Equal(pages.Count, recorder.Commands.Count);

        if(signed) {
            using HttpResponseMessage initial = await client.GetAsync(first, ct);
            initial.EnsureSuccessStatusCode();
            string firstLink = Assert.Single(initial.Headers.GetValues("Link"));
            Assert.NotNull(initial.Headers.ETag);

            using HttpRequestMessage conditional = new(HttpMethod.Get, first);
            conditional.Headers.IfNoneMatch.Add(initial.Headers.ETag);
            using HttpResponseMessage unchanged = await client.SendAsync(conditional, ct);
            Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
            Assert.Equal(initial.Headers.ETag, unchanged.Headers.ETag);
            Assert.Equal(firstLink, Assert.Single(unchanged.Headers.GetValues("Link")));
        }

        static Asset Row(long id, int priority, string fileName = name, bool deleted = false) => new() {
            Id = id, FileName = fileName, Priority = priority, FileSize = 300,
            IsDeleted = deleted, StoragePath = "/not-in-response"
        };
    }

    public sealed record AssetCursorPage(AssetSummary[] Items);
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(CursorPaginationHttpTests.AssetCursorPage))]
internal sealed partial class CursorHttpJson : JsonSerializerContext;
