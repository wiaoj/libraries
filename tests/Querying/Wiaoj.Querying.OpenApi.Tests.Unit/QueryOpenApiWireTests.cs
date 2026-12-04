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
}
