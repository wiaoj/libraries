using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using Wiaoj.Pagination.AspNetCore;
using Wiaoj.Primitives.Collections;
using Wiaoj.Primitives.Hashing;

namespace Wiaoj.Pagination.OpenApi.Tests.Integration;

[Trait("Category", "Integration")]
[Trait("Feature", "Pagination")]
[Trait("Component", "Conditional requests")]
public sealed class PaginationConditionalRequestTests {
    private const string PagePath = "/items";
    private const string QueryPath = "/query-items";
    private static readonly HttpMethod QueryMethod = new(HttpMethods.Query);

    public sealed record QuerySelection(string Item);

    private static PagedResult<string> Page(string item) => new(
        new EquatableArray<string>(item),
        new PageMetadata(totalCount: 20, page: 2, size: 2));

    private sealed class Host : IAsyncDisposable {
        private readonly WebApplication _app;
        private readonly Func<int> _readEffectCount;

        private Host(WebApplication app, Func<int> readEffectCount) {
            _app = app;
            _readEffectCount = readEffectCount;
            Client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) {
                BaseAddress = new Uri(app.Urls.Single())
            };
        }

        public HttpClient Client { get; }
        public int EffectCount => _readEffectCount();

        public static async Task<Host> StartAsync(CancellationToken cancellationToken) {
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
            builder.Services.AddOpenApi(options => options.AddWiaojPagination());

            WebApplication app = builder.Build();
            int effectCount = 0;
            app.MapMethods(PagePath, [HttpMethods.Get, HttpMethods.Head, HttpMethods.Post, HttpMethods.Put],
                (HttpRequest request) => {
                    if(!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)) {
                        Interlocked.Increment(ref effectCount);
                    }

                    return TypedResults.Ok(Page("item"));
                }).WithPagination();
            app.MapMethods(QueryPath, [HttpMethods.Query],
                ([FromBody] QuerySelection selection) => TypedResults.Ok(Page(selection.Item))).WithPagination();
            app.MapOpenApi();

            try {
                await app.StartAsync(cancellationToken);
                return new Host(app, () => Volatile.Read(ref effectCount));
            } catch {
                await app.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync() {
            Client.Dispose();
            await _app.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task Revalidates_read_requests_with_multiple_etags_without_changing_the_wire_headers(string method) {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using Host host = await Host.StartAsync(cancellationToken);
        using HttpResponseMessage initial = await host.Client.GetAsync(PagePath, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        byte[] body = await initial.Content.ReadAsByteArrayAsync(cancellationToken);
        string etag = Assert.Single(initial.Headers.GetValues(HeaderNames.ETag));
        Assert.Equal($"W/\"{XxHash3.Compute(body.AsSpan()):x}\"", etag);
        string link = Assert.Single(initial.Headers.GetValues(HeaderNames.Link));

        using HttpRequestMessage conditional = new(new HttpMethod(method), PagePath);
        Assert.True(conditional.Headers.TryAddWithoutValidation(HeaderNames.IfNoneMatch,
            ["W/\"unrelated\"", etag[2..]]));
        using HttpResponseMessage revalidated = await host.Client.SendAsync(conditional, cancellationToken);

        Assert.Equal(HttpStatusCode.NotModified, revalidated.StatusCode);
        Assert.Equal(etag, Assert.Single(revalidated.Headers.GetValues(HeaderNames.ETag)));
        Assert.Equal(link, Assert.Single(revalidated.Headers.GetValues(HeaderNames.Link)));
        Assert.Empty(await revalidated.Content.ReadAsByteArrayAsync(cancellationToken));
        Assert.Equal(0, host.EffectCount);
    }

    [Theory]
    [InlineData("POST", false)]
    [InlineData("POST", true)]
    [InlineData("PUT", false)]
    public async Task Preserves_the_handler_response_and_effect_on_other_methods(string method, bool wildcard) {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using Host host = await Host.StartAsync(cancellationToken);
        using HttpResponseMessage initial = await host.Client.GetAsync(PagePath, cancellationToken);
        initial.EnsureSuccessStatusCode();
        string etag = Assert.Single(initial.Headers.GetValues(HeaderNames.ETag));

        using HttpRequestMessage request = new(new HttpMethod(method), PagePath);
        Assert.True(request.Headers.TryAddWithoutValidation(HeaderNames.IfNoneMatch, wildcard ? "*" : etag[2..]));
        using HttpResponseMessage result = await host.Client.SendAsync(request, cancellationToken);

        Assert.Equal(1, host.EffectCount);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(etag, Assert.Single(result.Headers.GetValues(HeaderNames.ETag)));
        Assert.Equal(initial.Headers.GetValues(HeaderNames.Link), result.Headers.GetValues(HeaderNames.Link));
        Assert.Equal(await initial.Content.ReadAsByteArrayAsync(cancellationToken),
            await result.Content.ReadAsByteArrayAsync(cancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_uses_weak_comparison_against_the_representation_selected_by_its_body(bool strongSpelling) {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using Host host = await Host.StartAsync(cancellationToken);
        using HttpResponseMessage initial = await SendQueryAsync(host, "alpha", null, cancellationToken);

        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        byte[] body = await initial.Content.ReadAsByteArrayAsync(cancellationToken);
        Assert.Contains("alpha", await initial.Content.ReadAsStringAsync(cancellationToken));
        string etag = Assert.Single(initial.Headers.GetValues(HeaderNames.ETag));
        Assert.Equal($"W/\"{XxHash3.Compute(body.AsSpan()):x}\"", etag);
        string link = Assert.Single(initial.Headers.GetValues(HeaderNames.Link));
        string condition = strongSpelling ? etag[2..] : etag;

        using HttpResponseMessage same = await SendQueryAsync(host, "alpha", condition, cancellationToken);
        Assert.Equal(HttpStatusCode.PreconditionFailed, same.StatusCode);
        Assert.Equal(etag, Assert.Single(same.Headers.GetValues(HeaderNames.ETag)));
        Assert.Equal(link, Assert.Single(same.Headers.GetValues(HeaderNames.Link)));
        Assert.Empty(await same.Content.ReadAsByteArrayAsync(cancellationToken));

        using HttpResponseMessage different = await SendQueryAsync(host, "beta", condition, cancellationToken);
        Assert.Equal(HttpStatusCode.OK, different.StatusCode);
        Assert.NotEqual(etag, Assert.Single(different.Headers.GetValues(HeaderNames.ETag)));
        Assert.Equal(link, Assert.Single(different.Headers.GetValues(HeaderNames.Link)));
        Assert.Contains("beta", await different.Content.ReadAsStringAsync(cancellationToken));
        Assert.Equal(0, host.EffectCount);
    }

    private static async Task<HttpResponseMessage> SendQueryAsync(
        Host host, string item, string? ifNoneMatch, CancellationToken cancellationToken) {
        using HttpRequestMessage request = new(QueryMethod, QueryPath) {
            Content = JsonContent.Create(new QuerySelection(item))
        };
        if(ifNoneMatch is not null) {
            Assert.True(request.Headers.TryAddWithoutValidation(HeaderNames.IfNoneMatch, ifNoneMatch));
        }
        return await host.Client.SendAsync(request, cancellationToken);
    }

    [Fact]
    public async Task Documents_304_only_for_the_methods_the_filter_revalidates() {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using Host host = await Host.StartAsync(cancellationToken);
        string json = await host.Client.GetStringAsync("/openapi/v1.json", cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement paths = document.RootElement.GetProperty("paths");
        JsonElement methods = paths.GetProperty(PagePath);

        Assert.True(methods.GetProperty("get").GetProperty("responses").TryGetProperty("304", out _));
        Assert.True(methods.GetProperty("head").GetProperty("responses").TryGetProperty("304", out _));
        JsonElement postResponses = methods.GetProperty("post").GetProperty("responses");
        Assert.False(postResponses.TryGetProperty("304", out _));
        string? description = postResponses.GetProperty("200").GetProperty("headers")
            .GetProperty(HeaderNames.ETag).GetProperty("description").GetString();
        Assert.DoesNotContain("If-None-Match", description);

        // OpenAPI versions without custom operations may omit QUERY. It must not be advertised as
        // a different verb. If the host can emit QUERY, the operation must match the runtime contract.
        if(paths.TryGetProperty(QueryPath, out JsonElement queryPath)) {
            Assert.All(queryPath.EnumerateObject(), property => {
                Assert.Equal("query", property.Name);
                JsonElement responses = property.Value.GetProperty("responses");
                Assert.True(responses.TryGetProperty("412", out _));
                Assert.False(responses.TryGetProperty("304", out _));
            });
        }
    }
}
