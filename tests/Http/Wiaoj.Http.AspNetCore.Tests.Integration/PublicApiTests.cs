using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Wiaoj.Http.AspNetCore.Tests.Integration;

public sealed class PublicApiTests {
    [Theory]
    [InlineData(200)]
    [InlineData(404)]
    public async Task Date_only_representation_and_cache_stamp_only_successful_reads(int finalStatus) {
        var date = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        var representation = HttpRepresentation.Existing(lastModified:date);
        var cache = new ResponseCachePolicy { CacheControl = CacheControl.Private(TimeSpan.FromMinutes(1)), Vary = VaryList.Of("Accept-Language") };
        using var host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app => app.Run(async context => {
            if(context.HandlePreconditions(representation,cache).IsHandled) return;
            context.Response.StatusCode = finalStatus;
            await context.Response.WriteAsync("body",context.RequestAborted);
        }))).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = host.GetTestClient();
        using var response = await client.GetAsync("/",TestContext.Current.CancellationToken);
        Assert.Equal(finalStatus,(int)response.StatusCode);
        Assert.Equal(finalStatus == 200,response.Headers.Contains("Cache-Control"));
        Assert.Equal(finalStatus == 200,response.Content.Headers.Contains("Last-Modified"));
        Assert.Equal(finalStatus == 200,response.Headers.Contains("Vary"));
    }
    [Fact]
    public async Task Date_only_revalidation_writes_304_without_requiring_an_entity_tag() {
        var date = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        var representation = HttpRepresentation.Existing(lastModified:date);
        var cache = new ResponseCachePolicy { CacheControl = CacheControl.Public(TimeSpan.FromMinutes(1)) };
        using var host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app => app.Run(async context => {
            if(context.HandlePreconditions(representation,cache).IsHandled) return;
            await context.Response.WriteAsync("body",context.RequestAborted);
        }))).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = host.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get,"/");
        request.Headers.IfModifiedSince = date;
        using var response = await client.SendAsync(request,TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotModified,response.StatusCode);
        Assert.False(response.Headers.Contains("ETag"));
        Assert.Equal("public, max-age=60",response.Headers.CacheControl!.ToString());
        Assert.Equal("",await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task Started_responses_reject_conditional_handling() {
        using var host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app => app.Run(async context => {
            await context.Response.StartAsync(context.RequestAborted);
            Assert.Throws<InvalidOperationException>(() => context.HandlePreconditions(HttpRepresentation.Existing()));
        }))).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = host.GetTestClient();
        using var response = await client.GetAsync("/",TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);
    }
}
