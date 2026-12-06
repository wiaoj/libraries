using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Wiaoj.Querying.AspNetCore;

namespace Wiaoj.Querying.OpenApi.Tests.Unit;

[Trait("Category", "Integration")]
public sealed class QueryOpenApiWireTests {
    public sealed record Asset(int Id, int Priority, string[] Tags);

    [Theory]
    [InlineData(OpenApiSpecVersion.OpenApi3_1, "3.1.")]
    [InlineData(OpenApiSpecVersion.OpenApi3_2, "3.2.")]
    public async Task Real_document_describes_each_query_transport_once(OpenApiSpecVersion version, string versionPrefix) {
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
            options.AddWiaojQuerying();
        });

        await using WebApplication app = builder.Build();
        Asset[] rows = [new(1, 3, ["a", "b"]), new(2, 4, ["a"]), new(3, 1, ["b"])];
        app.MapMethods("/assets", [HttpMethods.Get, HttpMethods.Query], (Query<Asset> query, QuerySchema<Asset> schema) =>
            rows.AsQueryable().ApplyValidatedQuery(query.Value, schema).Select(a => a.Id).ToArray())
            .WithQueryValidation<Asset>();
        app.MapOpenApi();
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", ct));
        Assert.StartsWith(versionPrefix, json.RootElement.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        JsonElement path = json.RootElement.GetProperty("paths").GetProperty("/assets");
        JsonElement get = path.GetProperty("get");
        JsonElement query;
        if(version == OpenApiSpecVersion.OpenApi3_2) {
            Assert.False(path.TryGetProperty("x-oai-additionalOperations", out _));
            query = path.GetProperty("query");
        } else {
            Assert.False(path.TryGetProperty("query", out _));
            query = path.GetProperty("x-oai-additionalOperations").GetProperty("QUERY");
        }

        Assert.False(get.TryGetProperty("requestBody", out _));
        foreach(JsonElement operation in new[] { get, query }) {
            JsonElement[] parameters = operation.GetProperty("parameters").EnumerateArray().ToArray();
            string[] names = parameters.Select(p => p.GetProperty("name").GetString()!).ToArray();
            Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
            JsonElement tag = Parameter("tag");
            Assert.Equal("query", tag.GetProperty("in").GetString());
            Assert.True(!tag.TryGetProperty("style", out JsonElement style) || style.GetString() == "form");
            Assert.True(!tag.TryGetProperty("explode", out JsonElement explode) || explode.GetBoolean());
            JsonElement tagSchema = tag.GetProperty("schema");
            Assert.Equal("array", tagSchema.GetProperty("type").GetString());
            Assert.Equal("string", tagSchema.GetProperty("items").GetProperty("type").GetString());
            Assert.Contains("Priority", Parameter("sort").GetProperty("description").GetString(), StringComparison.Ordinal);
            Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("Accept-Query", out _));

            JsonElement Parameter(string name) => Assert.Single(parameters, p => p.GetProperty("name").GetString() == name);
        }

        Assert.True(query.TryGetProperty("requestBody", out JsonElement requestBody), "HTTP QUERY must document its request body.");
        Assert.True(!requestBody.TryGetProperty("required", out JsonElement required) || !required.GetBoolean());
        JsonElement content = requestBody.GetProperty("content");
        Assert.True(content.TryGetProperty("text/plain", out _));
        JsonElement bodyProperties = content.GetProperty("application/json").GetProperty("schema").GetProperty("properties");
        Assert.True(bodyProperties.TryGetProperty("sort", out _));
        JsonElement filter = Assert.Single(bodyProperties.GetProperty("filters").GetProperty("items")
            .GetProperty("oneOf").EnumerateArray()).GetProperty("properties");
        Assert.Equal("tag", Assert.Single(filter.GetProperty("field").GetProperty("enum").EnumerateArray()).GetString());
        Assert.Equal("eq", Assert.Single(filter.GetProperty("op").GetProperty("enum").EnumerateArray()).GetString());
        Assert.Equal("string", filter.GetProperty("value").GetProperty("type").GetString());
        JsonElement responses = query.GetProperty("responses");
        Assert.True(responses.TryGetProperty("413", out _));
        Assert.True(responses.GetProperty("415").GetProperty("headers").TryGetProperty("Accept", out _));

        using HttpResponseMessage getResponse = await client.GetAsync("/assets?tag=a&tag=b&sort=-Priority", ct);
        int[] getIds = Assert.IsType<int[]>(await getResponse.Content.ReadFromJsonAsync<int[]>(ct));
        Assert.Equal([1], getIds);
        Assert.Contains("application/json", Assert.Single(getResponse.Headers.GetValues("Accept-Query")), StringComparison.Ordinal);

        using HttpRequestMessage request = new(new HttpMethod(HttpMethods.Query), "/assets") {
            Content = new StringContent("""
                {"sort":"-Priority","filters":[{"field":"tag","op":"eq","value":"a"},{"field":"tag","op":"eq","value":"b"}]}
                """, Encoding.UTF8, "application/json")
        };
        using HttpResponseMessage queryResponse = await client.SendAsync(request, ct);
        queryResponse.EnsureSuccessStatusCode();
        int[] queryIds = Assert.IsType<int[]>(await queryResponse.Content.ReadFromJsonAsync<int[]>(ct));
        Assert.Equal([1], queryIds);
    }
    public sealed record StateRow(string Title, string State);
    public sealed record FilterOnlyRow(string State);
    public sealed record ComputedSearchRow(string First, string Last);

    [Fact]
    public async Task Endpoint_owned_parameters_and_query_only_posts_follow_the_documented_contract() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddQuerying(q => q
            .AddSchema<StateRow>(schema => {
                schema.SearchIn(x => x.Title);
                schema.Property(x => x.State).HasName("state").AllowFilter(QueryOperator.Equal);
                schema.CustomFilter<string>("status", (x, value) => x.State == value)
                    .AllowFilter(QueryOperator.Equal).Describe("Running, Completed or Cancelled.");
            })
            .AddSchema<FilterOnlyRow>(schema =>
                schema.Property(x => x.State).HasName("state").AllowFilter(QueryOperator.Equal))
            .AddSchema<ComputedSearchRow>(schema => schema.SearchIn(x => x.First + " " + x.Last)));
        builder.Services.AddOpenApi(o => o.AddWiaojQuerying());

        await using WebApplication app = builder.Build();
        app.MapGet("/owned", (Query<StateRow> query) => Results.Ok())
            .WithQueryValidation<StateRow>(o => o.SelfDocumentedQueryParameters.Add("Q"))
            .AddOpenApiOperationTransformer((operation, _, _) => {
                operation.Parameters ??= [];
                operation.Parameters.Add(new OpenApiParameter {
                    Name = "q", In = ParameterLocation.Query, Description = "Search by title only.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                });
                return Task.CompletedTask;
            });
        app.MapPost("/query-only", (Query<FilterOnlyRow> query) => query.Value.Filters.Count)
            .WithQueryValidation<FilterOnlyRow>(o => o.DescribeBody = false);
        app.MapPost("/default", (Query<FilterOnlyRow> query) => query.Value.Filters.Count)
            .WithQueryValidation<FilterOnlyRow>();
        app.MapPost("/search", (Query<StateRow> query) => Results.Ok()).WithQueryValidation<StateRow>();
        app.MapGet("/computed", (Query<ComputedSearchRow> query) => Results.Ok()).WithQueryValidation<ComputedSearchRow>();
        app.MapOpenApi();
        await app.StartAsync(ct);

        using HttpClient client = app.GetTestClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", ct));
        JsonElement paths = document.RootElement.GetProperty("paths");
        JsonElement owned = Operation("/owned", "get");
        Assert.Equal("Search by title only.", Parameter(owned, "q").GetProperty("description").GetString());
        Assert.Equal("Running, Completed or Cancelled.", Parameter(owned, "status").GetProperty("description").GetString());
        Assert.Equal("state equals the value.", Parameter(owned, "state").GetProperty("description").GetString());
        Assert.Equal("Free-text search across the fields the schema marks searchable.",
            Parameter(Operation("/computed", "get"), "q").GetProperty("description").GetString());
        Assert.True(JsonBodyProperties(Operation("/search", "post")).TryGetProperty("q", out _));

        JsonElement queryOnly = Operation("/query-only", "post");
        Assert.False(queryOnly.TryGetProperty("requestBody", out _));
        Assert.Equal("state", Parameter(queryOnly, "state").GetProperty("name").GetString());
        Assert.DoesNotContain(queryOnly.GetProperty("parameters").EnumerateArray(),
            item => item.GetProperty("name").GetString() == "q");
        JsonElement queryOnlyResponses = queryOnly.GetProperty("responses");
        Assert.True(queryOnlyResponses.TryGetProperty("400", out _));
        Assert.False(queryOnlyResponses.TryGetProperty("413", out _));
        Assert.False(queryOnlyResponses.TryGetProperty("415", out _));

        JsonElement normal = Operation("/default", "post");
        Assert.False(JsonBodyProperties(normal).TryGetProperty("q", out _));
        Assert.DoesNotContain("q=text", TextBodyDescription(normal), StringComparison.Ordinal);
        Assert.Contains("q=text", TextBodyDescription(Operation("/search", "post")), StringComparison.Ordinal);
        Assert.True(normal.GetProperty("responses").TryGetProperty("413", out _));
        Assert.True(normal.GetProperty("responses").TryGetProperty("415", out _));

        using HttpResponseMessage urlResponse = await client.PostAsync("/query-only?state=Running", null, ct);
        urlResponse.EnsureSuccessStatusCode();
        Assert.Equal(1, await urlResponse.Content.ReadFromJsonAsync<int>(ct));

        const string filters = """{"filters":[{"field":"state","value":"Running"}]}""";
        using HttpResponseMessage defaultBodyResponse = await client.PostAsync("/default", new StringContent(filters, Encoding.UTF8, "application/json"), ct);
        defaultBodyResponse.EnsureSuccessStatusCode();
        Assert.Equal(1, await defaultBodyResponse.Content.ReadFromJsonAsync<int>(ct));

        // DescribeBody is an OpenAPI opt-out, not a hidden runtime binder change.
        using HttpResponseMessage retainedBodyResponse = await client.PostAsync("/query-only", new StringContent(filters, Encoding.UTF8, "application/json"), ct);
        retainedBodyResponse.EnsureSuccessStatusCode();
        Assert.Equal(1, await retainedBodyResponse.Content.ReadFromJsonAsync<int>(ct));

        JsonElement Operation(string path, string method) => paths.GetProperty(path).GetProperty(method);
        static JsonElement Parameter(JsonElement operation, string name) => Assert.Single(operation.GetProperty("parameters").EnumerateArray(),
            item => item.GetProperty("name").GetString() == name);
        static string TextBodyDescription(JsonElement operation) => operation.GetProperty("requestBody").GetProperty("content")
            .GetProperty("text/plain").GetProperty("schema").GetProperty("description").GetString()!;
        static JsonElement JsonBodyProperties(JsonElement operation) => operation.GetProperty("requestBody").GetProperty("content")
            .GetProperty("application/json").GetProperty("schema").GetProperty("properties");
    }

    [Fact]
    public void Descriptor_tracks_aliased_and_search_only_members_without_registering_filters() {
        QuerySchema<ComputedSearchRow> schema = new();
        schema.SearchIn(x => x.First, x => x.Last, x => x.Last);
        schema.Property(x => x.First).HasName("givenName").AllowFilter(QueryOperator.Equal);

        IReadOnlyList<QueryFieldDescriptor> descriptors = schema.DescribeFields();
        Assert.Equal(2, descriptors.Count);
        Assert.True(Assert.Single(descriptors, x => x.Name == "givenName").IsSearchable);
        QueryFieldDescriptor last = Assert.Single(descriptors, x => x.Name == nameof(ComputedSearchRow.Last));
        Assert.True(last.IsSearchable);
        Assert.False(last.IsFilterable);
        Assert.False(last.IsSortable);
        Assert.Equal(1, schema.PropertyCount);
    }

    [Fact]
    public void A_search_only_member_cannot_shadow_an_explicit_wire_alias() {
        QuerySchema<ComputedSearchRow> schema = new();
        schema.SearchIn(x => x.Last);
        schema.Property(x => x.First).HasName("last").AllowFilter(QueryOperator.Equal);

        QueryFieldDescriptor field = Assert.Single(schema.DescribeFields());
        Assert.Equal("last", field.Name);
        Assert.True(field.IsFilterable);
        Assert.False(field.IsSearchable);
        Assert.True(schema.SupportsSearch);
    }
}
