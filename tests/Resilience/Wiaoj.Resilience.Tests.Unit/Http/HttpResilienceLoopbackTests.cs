using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Resilience.Http;

namespace Wiaoj.Resilience.Tests.Unit.Http;

public sealed class HttpResilienceLoopbackTests {
    [Fact]
    public async Task FactoryClientRetriesReadsButDoesNotReplayWritesOrLongRetryAfter() {
        var ct = TestContext.Current.CancellationToken;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using WebApplication app = builder.Build();
        int reads = 0, writes = 0, throttled = 0;

        app.MapGet("/read", () => Results.StatusCode(
            Interlocked.Increment(ref reads) == 1 ? 503 : 200));
        app.MapPost("/write", () => {
            Interlocked.Increment(ref writes);
            return Results.StatusCode(503);
        });
        app.MapGet("/throttled", (HttpContext context) => {
            Interlocked.Increment(ref throttled);
            context.Response.Headers.RetryAfter = "120";
            return Results.StatusCode(429);
        });

        await app.StartAsync(ct);
        ServiceCollection services = new();
        services.AddHttpClient("loopback", client => client.BaseAddress = new Uri(app.Urls.Single()))
            .AddWiaojRetryHandler(options => options.Delay = TimeSpan.Zero);
        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("loopback");

        using HttpResponseMessage read = await client.GetAsync("/read", ct);
        using HttpResponseMessage write = await client.PostAsync("/write", new StringContent("body"), ct);
        using HttpResponseMessage limited = await client.GetAsync("/throttled", ct);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, write.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(2, reads);
        Assert.Equal(1, writes);
        Assert.Equal(1, throttled);
    }
}
