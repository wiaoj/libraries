using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Wiaoj.Primitives.Collections;
using Wiaoj.Querying;
using System.Text.Json.Serialization;

namespace Wiaoj.Pagination.Client.Tests.Unit;

public sealed class HttpClientPaginationExtensionsTests {
    [Fact]
    public async Task Follows_Relative_And_Absolute_Next_Links_Without_Rewriting_The_Cursor() {
        using ScriptedHandler handler = new(
            Page("[1]", "</items?cursor=a%2Bb>; rel=\"next alternate\"", "</ignored>; rel=\"last\""),
            Page("[2]", "<https://catalog.test/items?cursor=second>; rel=\"next\""),
            Page("[3]"));
        using HttpClient client = Client(handler);

        List<int> items = [];
        await foreach(int[] page in client.PagesAsync(new Uri("items?q=one%20two", UriKind.Relative),
            TestJsonContext.Default.Int32Array, cancellationToken: TestContext.Current.CancellationToken)) {
            items.AddRange(page);
        }

        Assert.Equal([1, 2, 3], items);
        Assert.Equal(["https://catalog.test/items?q=one%20two", "https://catalog.test/items?cursor=a%2Bb",
            "https://catalog.test/items?cursor=second"], handler.Requests);
    }

    [Fact]
    public async Task Follows_The_Real_Pagination_Endpoint_And_Preserves_The_Query() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        await using WebApplication app = builder.Build();
        List<string> requestedTerms = [];
        app.MapGet("/items", (HttpContext context, int? page) => {
            int requestedPage = page ?? 1;
            requestedTerms.Add(context.Request.Query["q"].ToString());
            return new PagedResult<int>(new EquatableArray<int>(new[] { requestedPage }), new PageMetadata(3, requestedPage, 1));
        }).WithPagination(options => options.EnableETag = false);
        await app.StartAsync(ct);
        using HttpClient client = app.GetTestClient();
        QueryRequest request = QueryRequest.CreateBuilder().Search("a+b & c").Build();
        Uri start = new("/items" + request.ToQueryString(), UriKind.Relative);
        List<int> items = [];

        await foreach(JsonElement page in client.PagesAsync(start, TestJsonContext.Default.JsonElement, cancellationToken: ct)) {
            items.Add(page.GetProperty("items")[0].GetInt32());
        }

        Assert.Equal([1, 2, 3], items);
        Assert.Equal(["a+b & c", "a+b & c", "a+b & c"], requestedTerms);
    }

    [Theory]
    [InlineData("<https://other.test/page>; rel=next")]
    [InlineData("<http://catalog.test/page>; rel=next")]
    [InlineData("<https://catalog.test:8443/page>; rel=next")]
    [InlineData("<https://user@catalog.test/page>; rel=next")]
    [InlineData("</next>; rel=next, </other>; rel=next")]
    [InlineData("invalid")]
    public async Task Rejects_Unsafe_Or_Ambiguous_Links_Without_Fetching_A_Second_Page(string link) {
        using ScriptedHandler handler = new(Page("[1]", link));
        using HttpClient client = Client(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => DrainAsync(client));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Ignores_Next_Links_For_A_Different_Anchor() {
        using ScriptedHandler handler = new(Page("[1]", "</other>; rel=next; anchor=\"/different-page\""));
        using HttpClient client = Client(handler);

        await DrainAsync(client);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("</items>; rel=next", 3)]
    [InlineData("</other>; rel=next", 1)]
    public async Task Stops_Before_Requesting_A_Visited_Or_Out_Of_Budget_Page(string link, int maxPages) {
        using ScriptedHandler handler = new(Page("[1]", link));
        using HttpClient client = Client(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() => DrainAsync(client, maxPages));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Stopping_Enumeration_Does_Not_Fetch_The_Next_Page() {
        using ScriptedHandler handler = new(Page("[1]", "</other>; rel=next"));
        using HttpClient client = Client(handler);

        await foreach(int[] page in client.PagesAsync(new Uri("/items", UriKind.Relative),
            TestJsonContext.Default.Int32Array, cancellationToken: TestContext.Current.CancellationToken)) {
            Assert.Equal([1], page);
            break;
        }

        Assert.Single(handler.Requests);
        Assert.True(handler.ContentDisposed);
    }

    [Fact]
    public async Task Http_Error_Is_Not_Treated_As_End_Of_Pages() {
        using ScriptedHandler handler = new(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using HttpClient client = Client(handler);

        HttpRequestException error = await Assert.ThrowsAsync<HttpRequestException>(() => DrainAsync(client));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Cancelling_Enumeration_Does_Not_Queue_A_Request() {
        using ScriptedHandler handler = new();
        using HttpClient client = Client(handler);
        using CancellationTokenSource cancel = new();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach(var _ in client.PagesAsync(new Uri("/items", UriKind.Relative),
                TestJsonContext.Default.Int32Array, cancellationToken: TestContext.Current.CancellationToken).WithCancellation(cancel.Token)) { }
        });

        Assert.Empty(handler.Requests);
    }

    private static async Task DrainAsync(HttpClient client, int maxPages = 100) {
        await foreach(var _ in client.PagesAsync(new Uri("/items", UriKind.Relative),
            TestJsonContext.Default.Int32Array, maxPages, TestContext.Current.CancellationToken)) { }
    }

    private static HttpClient Client(HttpMessageHandler handler) =>
        new(handler, disposeHandler: false) { BaseAddress = new Uri("https://catalog.test/") };

    private static HttpResponseMessage Page(string json, params string[] links) {
        HttpResponseMessage message = new(HttpStatusCode.OK) { Content = new TrackingContent(json) };
        if(links.Length > 0) {
            message.Headers.TryAddWithoutValidation("Link", links);
        }
        return message;
    }

    private sealed class TrackingContent(string value) : StringContent(value) {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing) {
            this.Disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ScriptedHandler(params HttpResponseMessage[] responses) : HttpMessageHandler {
        public List<string> Requests { get; } = [];
        public bool ContentDisposed => responses[0].Content is TrackingContent { Disposed: true };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            this.Requests.Add(request.RequestUri!.AbsoluteUri);
            int index = this.Requests.Count - 1;
            Assert.InRange(index, 0, responses.Length - 1);
            return Task.FromResult(responses[index]);
        }
    }
}

[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class TestJsonContext : JsonSerializerContext;
