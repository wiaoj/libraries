using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Wiaoj.Http.AspNetCore.Tests.Integration;

/// <summary>Executes the real response lifecycle in memory, including OnStarting callbacks.</summary>
public sealed class ConditionalGetTests {
    private const string Cache = "public, max-age=60";

    private static async Task<IHost> CreateServer(int status = 200, bool weak = false) {
        var host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app => app.Run(async context => {
            context.Response.Headers.Vary = "Accept-Encoding";
            var etag = weak ? EntityTag.Weak("revision") : EntityTag.Strong("revision");
            if(ConditionalRequest.TryHandle(context, new ConditionalResponse(true) { Policy = new ConditionalGetPolicy(etag, Cache, "Accept-Language", "accept-encoding"), StampSuccessfulRead = true }, PreconditionEvaluationOptions.Default)) return;
            context.Response.StatusCode = status;
            // Successful-response Vary is intentionally the caller's responsibility.
            context.Response.Headers.AppendVary("Accept-Language");
            if(status != 204 && !HttpMethods.IsHead(context.Request.Method)) {
                await context.Response.WriteAsync("representation", context.RequestAborted);
            }
        }))).Build();
        try {
            await host.StartAsync(TestContext.Current.CancellationToken);
            return host;
        } catch {
            host.Dispose();
            throw;
        }
    }

    [Theory]
    [InlineData("\"revision\"")]
    [InlineData("W/\"revision\"")]
    [InlineData("\"other\", W/\"revision\"")]
    [InlineData("garbage, \"revision\"")]
    public async Task Matching_condition_short_circuits_body_and_repeats_cache_headers(string condition) {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("If-None-Match", condition);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("\"revision\"", response.Headers.ETag?.ToString());
        Assert.Equal(Cache, response.Headers.CacheControl?.ToString());
        Assert.Equal(new[] { "Accept-Encoding", "Accept-Language" }, response.Headers.Vary);
    }

    [Theory]
    [InlineData(null)] [InlineData("")] [InlineData("garbage")]
    [InlineData("\"different\"")] [InlineData("\"REVISION\"")]
    [InlineData("\"\"")] [InlineData("\"unterminated")]
    public async Task Nonmatching_or_wildcard_condition_runs_handler_and_stamps_final_200(string? condition) {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        if(condition is not null) request.Headers.TryAddWithoutValidation("If-None-Match", condition);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("representation", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("\"revision\"", response.Headers.ETag?.ToString());
        Assert.Equal(Cache, response.Headers.CacheControl?.ToString());
        Assert.Equal(new[] { "Accept-Encoding", "Accept-Language" }, response.Headers.Vary);
    }

    [Theory]
    [InlineData(201)] [InlineData(204)] [InlineData(302)]
    [InlineData(400)] [InlineData(404)] [InlineData(412)] [InlineData(500)]
    public async Task Deferred_stamp_does_not_add_cache_headers_to_non_200(int status) {
        using var server = await CreateServer(status);
        using var client = server.GetTestClient();
        using var response = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.False(response.Headers.Contains("ETag"));
        Assert.False(response.Headers.Contains("Cache-Control"));
    }

    [Fact]
    public async Task Weak_current_tag_matches_strong_condition_and_preserves_weak_response_tag() {
        using var server = await CreateServer(weak: true);
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"revision\"");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal("W/\"revision\"", response.Headers.ETag?.ToString());
    }

    [Fact]
    public async Task Multiple_condition_header_lines_are_combined() {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.TryAddWithoutValidation("If-None-Match", new[] { "\"other\"", "\"revision\"" });
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
    }

    [Fact]
    public async Task Head_revalidation_has_no_body() {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, "/");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"revision\"");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal("", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Successful_head_stamps_metadata_without_a_body() {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Head, "/");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"revision\"", response.Headers.ETag?.ToString());
        Assert.Equal(Cache, response.Headers.CacheControl?.ToString());
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("POST")] [InlineData("PUT")] [InlineData("DELETE")]
    public async Task Unsafe_methods_do_not_short_circuit_as_304(string method) {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), "/");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"revision\"");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
    }

    [Fact]
    [Trait("Category", "KnownLimitation")]
    public async Task Caller_must_check_resource_existence_before_invoking_helper_with_matching_tag() {
        using var server = await CreateServer(404);
        using var client = server.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/missing");
        request.Headers.TryAddWithoutValidation("If-None-Match", "\"revision\"");
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
    }

    [Fact]
    public async Task Nonmatching_request_does_not_capture_state_from_previous_request() {
        using var server = await CreateServer();
        using var client = server.GetTestClient();
        using var firstRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        firstRequest.Headers.TryAddWithoutValidation("If-None-Match", "\"revision\"");
        using var first = await client.SendAsync(firstRequest, TestContext.Current.CancellationToken);
        using var second = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal("representation", await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
}
