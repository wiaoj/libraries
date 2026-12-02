using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace Wiaoj.Http.AspNetCore.Tests.Integration;

public sealed class ConditionalGetPolicyTests {
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public async Task Shared_policy_is_request_independent_across_50_parallel_batches(bool revalidate) {
        var policy = new ConditionalGetPolicy(EntityTag.Strong("revision"), "public, max-age=60", "Accept-Language");
        using var host = new HostBuilder().ConfigureWebHost(web => web.UseTestServer().Configure(app => app.Run(async context => {
            context.Response.Headers.Vary = "Accept-Encoding";
            if(ConditionalRequest.TryHandle(context, new ConditionalResponse(true) { Policy = policy, StampSuccessfulRead = true }, PreconditionEvaluationOptions.Default)) return;
            context.Response.Headers.AppendVary("Accept-Language");
            await context.Response.WriteAsync("body", context.RequestAborted);
        }))).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        using var client = host.GetTestClient();
        for(int batch = 0; batch < 50; batch++) {
            await Task.WhenAll(Enumerable.Range(0,8).Select(async _ => {
                using var request = new HttpRequestMessage(HttpMethod.Get, "/");
                if(revalidate) request.Headers.TryAddWithoutValidation("If-None-Match", "W/\"revision\"");
                using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
                Assert.Equal(revalidate ? HttpStatusCode.NotModified : HttpStatusCode.OK, response.StatusCode);
                Assert.Equal("\"revision\"", response.Headers.ETag?.ToString());
                Assert.Equal("public, max-age=60", response.Headers.CacheControl?.ToString());
                Assert.Equal(new[] { "Accept-Encoding", "Accept-Language" }, response.Headers.Vary);
                Assert.Equal(revalidate ? "" : "body", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }));
        }
    }
}
