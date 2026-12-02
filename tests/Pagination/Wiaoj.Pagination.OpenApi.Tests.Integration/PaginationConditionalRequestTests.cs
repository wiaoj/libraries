using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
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

                    return TypedResults.Ok(new PagedResult<string>(
                        new EquatableArray<string>("item"),
                        new PageMetadata(totalCount: 20, page: 2, size: 2)));
                }).WithPagination();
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

    [Fact]
    public async Task Documents_304_only_for_the_methods_the_filter_revalidates() {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using Host host = await Host.StartAsync(cancellationToken);
        string json = await host.Client.GetStringAsync("/openapi/v1.json", cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement methods = document.RootElement.GetProperty("paths").GetProperty(PagePath);

        Assert.True(methods.GetProperty("get").GetProperty("responses").TryGetProperty("304", out _));
        Assert.True(methods.GetProperty("head").GetProperty("responses").TryGetProperty("304", out _));
        JsonElement postResponses = methods.GetProperty("post").GetProperty("responses");
        Assert.False(postResponses.TryGetProperty("304", out _));
        string? description = postResponses.GetProperty("200").GetProperty("headers")
            .GetProperty(HeaderNames.ETag).GetProperty("description").GetString();
        Assert.DoesNotContain("If-None-Match", description);
    }
}
