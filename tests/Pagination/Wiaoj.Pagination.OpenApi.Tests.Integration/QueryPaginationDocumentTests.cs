using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Primitives.Collections;
using Wiaoj.Querying;
using Wiaoj.Querying.AspNetCore;

namespace Wiaoj.Pagination.OpenApi.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class QueryPaginationDocumentTests {
    public sealed record Asset(int Id, int Priority, string[] Tags);

    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, true)]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, false)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, true)]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, false)]
    public async Task Querying_and_pagination_describe_the_same_real_endpoint(OpenApiSpecVersion version, bool queryingFirst) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddQuerying(q => q.AddSchema<Asset>(schema => {
            schema.Property(x => x.Priority).AllowSort();
            schema.CustomFilter<string>("tag", (row, tag) => row.Tags.Contains(tag))
                .AllowFilter(QueryOperator.Equal).AllowRepeated();
        }));
        builder.Services.AddOpenApi(options => {
            options.OpenApiVersion = version;
            if(queryingFirst) {
                options.AddWiaojQuerying().AddWiaojPagination();
            } else {
                options.AddWiaojPagination().AddWiaojQuerying();
            }
        });
        await using WebApplication app = builder.Build();
        Asset[] rows = [new(3, 10, ["doc"]), new(2, 20, ["doc", "live"]), new(1, 30, ["doc", "live"])];
        app.MapMethods("/assets", [HttpMethods.Get, HttpMethods.Query],
            (Query<Asset> query, CursorParameters paging, QuerySchema<Asset> schema) => {
                Asset[] selection = rows.AsQueryable().ApplyValidatedQuery(query.Value, schema).Take(paging.Limit + 1).ToArray();
                if(selection.Length == 0) return CursorResult<Asset>.Empty;
                return new CursorResult<Asset>(new EquatableArray<Asset>(selection.Take(paging.Limit).ToArray()),
                    new CursorMetadata(CursorToken.FromUtf8("fixture:start"), CursorToken.FromUtf8("fixture:end"),
                        hasPrevious: false, hasNext: selection.Length > paging.Limit));
            }).WithQueryValidation<Asset>(o => o.IgnoreParameters(PaginationParameters.All)).WithPagination();
        app.MapGet("/offset-assets", (Query<Asset> query, PageParameters paging, QuerySchema<Asset> schema) => {
            Asset[] selection = rows.AsQueryable().ApplyValidatedQuery(query.Value, schema).Take(paging.Size).ToArray();
            return new PagedResult<Asset>(new EquatableArray<Asset>(selection), new PageMetadata(rows.Length, paging.Page, paging.Size));
        }).WithQueryValidation<Asset>(o => o.IgnoreParameters(PaginationParameters.All)).WithPagination();
        app.MapOpenApi();
        await app.StartAsync(ct);

        using HttpClient client = app.GetTestClient();
        using JsonDocument document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", ct));
        JsonElement root = document.RootElement;
        Assert.StartsWith(version == OpenApiSpecVersion.OpenApi3_2 ? "3.2." : "3.1.", root.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        JsonElement assets = root.GetProperty("paths").GetProperty("/assets");
        JsonElement get = assets.GetProperty("get");
        JsonElement queryOperation = version == OpenApiSpecVersion.OpenApi3_2
            ? assets.GetProperty("query")
            : assets.GetProperty("x-oai-additionalOperations").GetProperty("QUERY");
        Assert.False(assets.TryGetProperty(version == OpenApiSpecVersion.OpenApi3_2 ? "x-oai-additionalOperations" : "query", out _));

        foreach(JsonElement operation in new[] { get, queryOperation }) {
            Dictionary<string, JsonElement> parameters = QueryParameters(operation);
            Assert.Equal("array", parameters["tag"].GetProperty("schema").GetProperty("type").GetString());
            Assert.Contains("Priority", parameters["sort"].GetProperty("description").GetString(), StringComparison.Ordinal);
            Assert.Equal("string", parameters["cursor"].GetProperty("schema").GetProperty("type").GetString());
            Assert.Equal("int32", parameters["limit"].GetProperty("schema").GetProperty("format").GetString());
            Assert.Contains("direction", parameters.Keys);
            Assert.DoesNotContain("page", parameters.Keys);
            Assert.DoesNotContain("size", parameters.Keys);

            JsonElement headers = operation.GetProperty("responses").GetProperty("200").GetProperty("headers");
            foreach(string expected in new[] { "Accept-Query", "Link", "ETag" }) {
                Assert.Single(headers.EnumerateObject(), h => h.Name.Equals(expected, StringComparison.OrdinalIgnoreCase));
            }
            JsonElement response = JsonResponseSchema(operation, root);
            JsonElement fields = response.GetProperty("properties");
            Assert.Equal("array", fields.GetProperty("items").GetProperty("type").GetString());
            JsonElement metadata = Resolve(fields.GetProperty("metadata"), root).GetProperty("properties");
            AssertNullableString(metadata.GetProperty("startCursor"));
            AssertNullableString(metadata.GetProperty("endCursor"));
            Assert.Equal("boolean", metadata.GetProperty("hasNext").GetProperty("type").GetString());
        }

        Assert.False(get.TryGetProperty("requestBody", out _));
        Assert.True(get.GetProperty("responses").TryGetProperty("304", out _));
        Assert.False(get.GetProperty("responses").TryGetProperty("412", out _));
        Assert.True(queryOperation.GetProperty("requestBody").GetProperty("content").TryGetProperty("application/json", out _));
        Assert.True(queryOperation.GetProperty("responses").TryGetProperty("412", out _));
        Assert.False(queryOperation.GetProperty("responses").TryGetProperty("304", out _));

        JsonElement offset = root.GetProperty("paths").GetProperty("/offset-assets").GetProperty("get");
        Dictionary<string, JsonElement> offsetParameters = QueryParameters(offset);
        Assert.Contains("tag", offsetParameters.Keys);
        Assert.Equal("int64", offsetParameters["page"].GetProperty("schema").GetProperty("format").GetString());
        Assert.Equal("int32", offsetParameters["size"].GetProperty("schema").GetProperty("format").GetString());
        Assert.DoesNotContain("cursor", offsetParameters.Keys);
        JsonElement offsetMetadata = Resolve(JsonResponseSchema(offset, root).GetProperty("properties").GetProperty("metadata"), root)
            .GetProperty("properties");
        Assert.Equal("int64", offsetMetadata.GetProperty("totalCount").GetProperty("format").GetString());
        Assert.Equal("int64", offsetMetadata.GetProperty("page").GetProperty("format").GetString());

        const string url = "/assets?tag=doc&tag=live&sort=-Priority&limit=1";
        using HttpResponseMessage initial = await client.GetAsync(url, ct);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        string etag = Assert.Single(initial.Headers.GetValues("ETag"));
        Assert.Contains("rel=\"next\"", Assert.Single(initial.Headers.GetValues("Link")), StringComparison.Ordinal);
        Assert.Contains("application/json", Assert.Single(initial.Headers.GetValues("Accept-Query")), StringComparison.Ordinal);
        using JsonDocument body = JsonDocument.Parse(await initial.Content.ReadAsByteArrayAsync(ct));
        Assert.Equal(1, Assert.Single(body.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.String, body.RootElement.GetProperty("metadata").GetProperty("endCursor").ValueKind);

        using HttpRequestMessage getAgain = new(HttpMethod.Get, url);
        getAgain.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using HttpResponseMessage notModified = await client.SendAsync(getAgain, ct);
        Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
        Assert.Empty(await notModified.Content.ReadAsByteArrayAsync(ct));

        using HttpRequestMessage conditional = new(new HttpMethod(HttpMethods.Query), "/assets?limit=1") {
            Content = new StringContent("""
                {"sort":"-Priority","filters":[{"field":"tag","op":"eq","value":"doc"},{"field":"tag","op":"eq","value":"live"}]}
                """, Encoding.UTF8, "application/json")
        };
        conditional.Headers.TryAddWithoutValidation("If-None-Match", etag);
        using HttpResponseMessage preconditionFailed = await client.SendAsync(conditional, ct);
        Assert.Equal(HttpStatusCode.PreconditionFailed, preconditionFailed.StatusCode);

        using JsonDocument empty = JsonDocument.Parse(await client.GetStringAsync("/assets?tag=missing", ct));
        JsonElement emptyMetadata = empty.RootElement.GetProperty("metadata");
        Assert.Equal(JsonValueKind.Null, emptyMetadata.GetProperty("startCursor").ValueKind);
        Assert.Equal(JsonValueKind.Null, emptyMetadata.GetProperty("endCursor").ValueKind);
    }

    private static Dictionary<string, JsonElement> QueryParameters(JsonElement operation) =>
        operation.GetProperty("parameters").EnumerateArray()
            .Where(p => p.GetProperty("in").GetString() == "query")
            .ToDictionary(p => p.GetProperty("name").GetString()!, StringComparer.OrdinalIgnoreCase);

    private static JsonElement JsonResponseSchema(JsonElement operation, JsonElement root) => Resolve(
        operation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json")
            .GetProperty("schema"), root);

    private static JsonElement Resolve(JsonElement schema, JsonElement root) =>
        schema.TryGetProperty("$ref", out JsonElement reference)
            ? root.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
            : schema;

    private static void AssertNullableString(JsonElement cursor) {
        Assert.Equal(["null", "string"], cursor.GetProperty("type").EnumerateArray()
            .Select(type => type.GetString()).Order(StringComparer.Ordinal).ToArray());
    }
}
