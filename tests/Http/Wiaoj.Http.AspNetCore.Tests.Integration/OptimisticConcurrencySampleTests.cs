using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Wiaoj.Samples.Http.AspNetCore;

namespace Wiaoj.Http.AspNetCore.Tests.Integration;

public sealed class OptimisticConcurrencySampleTests {
    [Fact]
    public async Task Runnable_typed_client_covers_missing_create_and_competing_updates() {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapDocuments(new DemoDocumentStore(), new HttpPreconditionOptions { Limits = new(4096, 32) });
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        await DocumentClient.VerifyAsync(client);
    }

    [Fact]
    public async Task Missing_get_and_head_remain_ordinary_404_regardless_of_conditions() {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapDocuments(new DemoDocumentStore(), HttpPreconditionOptions.Default);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();
        foreach(var method in new[] { HttpMethod.Get, HttpMethod.Head }) {
            using var request = new HttpRequestMessage(method, "/documents/missing");
            request.Headers.SetIfMatch(EntityTagCondition.Any);
            request.Headers.SetIfNoneMatch(EntityTagCondition.Any);
            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(response.Headers.Contains("ETag"));
        }
    }

    [Fact]
    public async Task Stale_or_missing_if_match_fails_before_the_request_body_is_read() {
        var store = new DemoDocumentStore();
        Assert.True(store.TryWrite("existing", null, [1], out var first));
        foreach(string id in new[] { "existing", "missing" }) {
            var context = new DefaultHttpContext();
            context.Request.Method = "PUT";
            context.Request.Headers.SetIfMatch(EntityTagCondition.Of(EntityTag.Strong("stale")));
            context.Request.Body = new CallbackBody(() => throw new InvalidOperationException("Must not read a rejected body."));
            await DocumentEndpoints.PutAsync(context, id, store, HttpPreconditionOptions.Default);
            Assert.Equal(StatusCodes.Status412PreconditionFailed, context.Response.StatusCode);
        }
        Assert.Same(first, store.Read("existing"));
        Assert.Null(store.Read("missing"));
    }

    [Fact]
    public async Task Revision_changed_after_http_evaluation_is_rejected_atomically_without_stamping_old_tag() {
        var store = new DemoDocumentStore();
        Assert.True(store.TryWrite("item", null, [1], out var first));
        var context = new DefaultHttpContext();
        context.Request.Method = "PUT";
        context.Request.Headers.SetIfMatch(EntityTagCondition.Of(first.Tag));
        DocumentSnapshot? concurrent = null;
        context.Request.Body = new CallbackBody(() => Assert.True(store.TryWrite("item", first.Revision, [2], out concurrent)));

        var result = await DocumentEndpoints.PutAsync(context, "item", store, HttpPreconditionOptions.Default);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.False(context.Response.Headers.ContainsKey("ETag"));
        Assert.Same(concurrent, store.Read("item"));
        Assert.Equal(new byte[] { 2 }, store.Read("item")!.Content);
    }

    [Fact]
    public void Store_compare_and_swap_allows_one_winner_for_creation_and_one_for_each_revision() {
        var store = new DemoDocumentStore();
        Assert.Equal(1, Enumerable.Range(0, 32).AsParallel().Count(attempt => store.TryWrite("item", null, [1], out _)));
        var selected = store.Read("item")!;
        Assert.Equal(1, Enumerable.Range(0, 32).AsParallel().Count(attempt => store.TryWrite("item", selected.Revision, [2], out _)));
        var saved = store.Read("item")!;
        Assert.NotEqual(selected.Revision, saved.Revision);
        Assert.True(selected.Tag != saved.Tag);
    }

    private sealed class CallbackBody(Action beforeCopy) : MemoryStream([3]) {
        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) {
            beforeCopy();
            return base.CopyToAsync(destination, bufferSize, cancellationToken);
        }
    }
}
