using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;
using Wiaoj.Pagination.AspNetCore.Filters;
using Wiaoj.Primitives.Collections;

namespace Wiaoj.Pagination.AspNetCore.Tests.Unit;

public sealed class HttpAdoptionTests {
    [Fact]
    public void Long_next_and_last_pages_do_not_wrap_or_disappear_at_Int32_boundaries() {
        var metadata = new PageMetadata(long.MaxValue, int.MaxValue, 1);
        string header = Linking.Rfc8288LinkHeaderBuilder.Build(metadata, page => {
            Assert.InRange(page, 1L, long.MaxValue);
            return "/items?page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
        Assert.Contains("</items?page=2147483648>; rel=\"next\"", header);
        Assert.Contains("</items?page=9223372036854775807>; rel=\"last\"", header);
        Assert.Contains("rel=\"first\"", header); Assert.Contains("rel=\"prev\"", header);
        string boundary = Linking.Rfc8288LinkHeaderBuilder.Build(new PageMetadata(int.MaxValue, int.MaxValue - 1, 1), page => "/items?page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Contains("</items?page=2147483647>; rel=\"next\"", boundary);
        Assert.Contains("</items?page=2147483647>; rel=\"last\"", boundary);
        string final = Linking.Rfc8288LinkHeaderBuilder.Build(new PageMetadata(long.MaxValue, long.MaxValue, 1), page => "/items?page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain("rel=\"next\"", final);
        Assert.Contains("</items?page=9223372036854775806>; rel=\"prev\"", final);
    }
    [Fact]
    public async Task Repeated_values_delimiters_and_pathbase_survive_offset_links() {
        var context = new DefaultHttpContext(); context.Request.PathBase = "/tenant"; context.Request.Path = "/items/ü";
        context.Request.QueryString = new("?tag=a&tag=b&q=a%26b%3Dc%23d%2B%25&page=2&PAGE=99&size=10&blank=");
        var page = new PagedResult<string>(new EquatableArray<string>("one"), new PageMetadata(100, 2, 10));
        await PaginationEndpointFilter.Default.InvokeAsync(new DefaultEndpointFilterInvocationContext(context), _ => ValueTask.FromResult<object?>(TypedResults.Ok(page)));
        string next = ReadTarget(context.Response.Headers.Link.ToString(), "next");
        Assert.StartsWith("/tenant/items/%C3%BC?", next);
        var query = QueryHelpers.ParseQuery(new Uri("https://example.com" + next).Query);
        Assert.Equal(new[] { "a", "b" }, query["tag"].ToArray()); Assert.Equal("a&b=c#d+%", query["q"].ToString());
        Assert.Equal(new[] { "3" }, query["page"].ToArray()); Assert.Equal("10", query["size"].ToString());
        Assert.DoesNotContain("tag=a%2Cb", next);
        Assert.EndsWith("&page=3&size=10&blank=", next);
    }
    [Fact]
    public async Task Cursor_replacement_preserves_repeated_filters_and_removes_case_variants() {
        var context = new DefaultHttpContext(); context.Request.PathBase = "/tenant"; context.Request.Path = "/items";
        context.Request.QueryString = new("?tag=a&tag=b&CURSOR=old&cursor=older&DIRECTION=Backward&q=%2520");
        var cursor = CursorToken.FromUtf8("end");
        var page = new CursorResult<string>(new EquatableArray<string>("one"), new CursorMetadata(CursorToken.FromUtf8("start"), cursor, false, true));
        await PaginationEndpointFilter.Default.InvokeAsync(new DefaultEndpointFilterInvocationContext(context), _ => ValueTask.FromResult<object?>(TypedResults.Ok(page)));
        var query = QueryHelpers.ParseQuery(new Uri("https://example.com" + ReadTarget(context.Response.Headers.Link.ToString(), "next")).Query);
        Assert.Equal(new[] { cursor.Value }, query["cursor"].ToArray()); Assert.Equal("Forward", query["direction"].ToString());
        Assert.Equal(new[] { "a", "b" }, query["tag"].ToArray()); Assert.Equal("%20", query["q"].ToString());
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Real_transport_can_follow_the_next_link_with_repeated_and_reserved_data(bool http2) {
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = http2 ? HttpProtocols.Http2 : HttpProtocols.Http1));
        await using var app = builder.Build(); app.UsePathBase("/tenant");
        app.MapGet("/items", (HttpContext context) => {
            context.Response.Headers["X-Tags"] = context.Request.Query["tag"].ToString();
            context.Response.Headers["X-Q"] = context.Request.Query["q"].ToString();
            int pageNumber = int.Parse(context.Request.Query["page"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
            return TypedResults.Ok(new PagedResult<string>(new EquatableArray<string>("one"), new PageMetadata(100, pageNumber, 10)));
        }).WithPagination(options => options.EnableETag = false);
        app.MapGet("/long-items", (PageParameters paging) => TypedResults.Ok(
            new PagedResult<string>(new EquatableArray<string>("one"), new PageMetadata(long.MaxValue, paging.Page, paging.Size))))
            .WithPagination(options => options.EnableETag = false);
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        using var firstRequest = Request("/tenant/items?tag=a&tag=b&q=a%26b%3Dc%23d%2B%25&page=2");
        using var first = await client.SendAsync(firstRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode); Assert.Equal(http2 ? 2 : 1, first.Version.Major);
        var next = ReadTarget(ReadWire(first), "next");
        Assert.StartsWith("/tenant/items?", next);
        using var nextRequest = Request(next);
        using var second = await client.SendAsync(nextRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode); Assert.Equal("a,b", Assert.Single(second.Headers.GetValues("X-Tags")));
        Assert.Equal("a&b=c#d+%", Assert.Single(second.Headers.GetValues("X-Q")));
        var following = ReadTarget(ReadWire(second), "next");
        Assert.Equal("4", QueryHelpers.ParseQuery(new Uri(client.BaseAddress, following).Query)["page"].ToString());
        foreach(long page in new[] { 2147483648L, long.MaxValue }) {
            using var largeRequest = Request("/tenant/long-items?page=" + page.ToString(System.Globalization.CultureInfo.InvariantCulture) + "&size=1");
            using var large = await client.SendAsync(largeRequest, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, large.StatusCode); Assert.Equal(http2 ? 2 : 1, large.Version.Major);
            using var json = System.Text.Json.JsonDocument.Parse(await large.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(page, json.RootElement.GetProperty("metadata").GetProperty("page").GetInt64());
            string links = ReadWire(large);
            Assert.Equal(long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture), QueryHelpers.ParseQuery(new Uri(client.BaseAddress, ReadTarget(links, "last")).Query)["page"].ToString());
            Assert.Equal(page < long.MaxValue, links.Contains("rel=\"next\"", StringComparison.Ordinal));
        }
        using var invalidRequest = Request("/tenant/long-items?page=9223372036854775808");
        using var invalid = await client.SendAsync(invalidRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        HttpRequestMessage Request(string target) => new(HttpMethod.Get, target) { Version = http2 ? HttpVersion.Version20 : HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    }
    private static string ReadWire(HttpResponseMessage response) => string.Join(", ", response.Headers.GetValues("Link"));

    // These tests consume Pagination's wire-only four known relations without the paused HTTP assemblies.
    private static string ReadTarget(string header, string relation) {
        var match = Assert.Single(Regex.Matches(header, "<([^<>]+)>; rel=\"" + Regex.Escape(relation) + "\""));
        return match.Groups[1].Value;
    }
}
