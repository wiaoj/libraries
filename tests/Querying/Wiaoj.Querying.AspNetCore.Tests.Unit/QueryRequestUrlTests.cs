using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Json;
using Wiaoj.Querying.AspNetCore.Binders;

namespace Wiaoj.Querying.AspNetCore.Tests.Unit;

public sealed class QueryRequestUrlTests {
    [Fact]
    public async Task Builder_Url_And_Http_Binder_Preserve_Search_Sort_And_Filters() {
        QueryRequest expected = QueryRequest.CreateBuilder()
            .Search("a+b & c")
            .OrderByDescending("updatedAt")
            .OrderBy("name")
            .Equal("name", "İzmir +%&= #")
            .IsNull("archivedAt")
            .IsNotNull("publishedAt")
            .Equal("subtitle", string.Empty)
            .In("status", new[] { "active", "paused" })
            .Between("price", 1.25m, 9.5m)
            .Build();

        string encoded = expected.ToQueryString();
        CancellationToken ct = TestContext.Current.CancellationToken;
        Assert.StartsWith("?q=a%2Bb%20%26%20c&", encoded, StringComparison.Ordinal);
        Assert.Contains("name%5Beq%5D=%C4%B0zmir%20%2B%25%26%3D%20%23", encoded, StringComparison.Ordinal);
        Assert.Contains("&archivedAt%5BisNull%5D&", encoded, StringComparison.Ordinal);
        Assert.Contains("&subtitle%5Beq%5D=&", encoded, StringComparison.Ordinal);

        TaskCompletionSource<QueryRequest> bound = new(TaskCreationOptions.RunContinuationsAsynchronously);
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        await using WebApplication app = builder.Build();
        app.MapGet("/items", async (HttpContext context) => {
            bound.SetResult(await QueryRequestBinder.BindAsync(context));
            return Results.NoContent();
        });
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage response = await client.GetAsync("/items" + encoded, ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        QueryRequest actual = await bound.Task.WaitAsync(ct);
        Assert.Equal(expected, actual);
        Assert.Equal(expected.QueryHash, actual.QueryHash);
    }

    public sealed record TaggedItem(int Id, string[] Tags);

    [Theory]
    [InlineData("?tag=a&tag=b%3Ac", true, HttpStatusCode.OK)]
    [InlineData("?tag=a&tag=b%3Ac", false, HttpStatusCode.BadRequest)]
    [InlineData("?tag=a&tag%5Beq%5D=b%3Ac", true, HttpStatusCode.OK)]
    [InlineData("?tag=a&tag=b%3Ac&tag=d", true, HttpStatusCode.BadRequest)]
    [InlineData("?tag%5Bcontains%5D=a&tag%5Bcontains%5D=b", true, HttpStatusCode.BadRequest)]
    public async Task Http_Repeated_Filters_Require_All_Values_Only_When_Opted_In(
        string query, bool enable, HttpStatusCode status) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        QuerySchema<TaggedItem> schema = new();
        schema.CustomFilter<string>("tag", (row, tag) => row.Tags.Contains(tag))
            .AllowFilter(QueryOperator.Equal).AllowRepeated(enable);
        schema.ConfigureLimits(maxFilters: 2, maxInValues: 5, maxSortFields: 3);
        TaggedItem[] rows = [new(1, ["a", "b:c"]), new(2, ["a"]), new(3, ["b:c"])];
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(schema);
        await using WebApplication app = builder.Build();
        app.MapGet("/tagged", (Query<TaggedItem> request) =>
            rows.AsQueryable().ApplyValidatedQuery(request.Value, schema).Select(x => x.Id).ToArray())
            .WithQueryValidation<TaggedItem>();
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();
        using HttpResponseMessage response = await client.GetAsync("/tagged" + query, ct);
        Assert.Equal(status, response.StatusCode);

        if(status == HttpStatusCode.OK) {
            int[] initial = Assert.IsType<int[]>(await response.Content.ReadFromJsonAsync<int[]>(cancellationToken: ct));
            Assert.Equal([1], initial);
            QueryRequest request = QueryRequest.CreateBuilder().Equal("tag", "a").Equal("tag", "b:c").Build();
            using HttpResponseMessage encoded = await client.GetAsync("/tagged" + request.ToQueryString(), ct);
            Assert.Equal(HttpStatusCode.OK, encoded.StatusCode);
            int[] roundTripped = Assert.IsType<int[]>(await encoded.Content.ReadFromJsonAsync<int[]>(cancellationToken: ct));
            Assert.Equal([1], roundTripped);
        }
    }

    [Fact]
    public void Empty_Request_Returns_Nothing_Not_A_Question_Mark() {
        Assert.Equal(string.Empty, QueryRequest.Empty.ToQueryString());
        Assert.Equal(string.Empty, default(QueryRequest).ToQueryString());
    }

    [Fact]
    public void Repeated_Keys_Are_Not_Silently_Grouped_By_The_Binder() {
        QueryRequest request = QueryRequest.CreateBuilder()
            .Equal("tag", "a").Equal("name", "b").Equal("Tag", "c").Build();

        Assert.Throws<ArgumentException>("request", () => request.ToQueryString());
    }

    [Theory]
    [InlineData("tag[eq]", "a")]
    [InlineData("tag=value", "a")]
    [InlineData("tag", " a")]
    [InlineData("tag", "a ")]
    [InlineData("tag", null)]
    public void Unrepresentable_Filter_Does_Not_Emit_A_Different_Request(string field, string? value) {
        QueryRequest request = QueryRequest.CreateBuilder().Where(field, QueryOperator.Equal, value).Build();

        Assert.Throws<ArgumentException>("request", () => request.ToQueryString());
    }

    [Fact]
    public void Unrepresentable_Sort_Does_Not_Emit_A_Different_Request() {
        QueryRequest request = QueryRequest.CreateBuilder().OrderBy("name,price").Build();

        Assert.Throws<ArgumentException>("request", () => request.ToQueryString());
    }
}
