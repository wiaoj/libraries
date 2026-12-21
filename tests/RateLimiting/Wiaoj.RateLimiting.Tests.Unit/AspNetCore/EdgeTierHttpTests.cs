using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.RateLimiting.Tests.Unit.AspNetCore;

[Trait("Category", "Unit")]
[Trait("Component", "AspNetCore")]
[Trait("Feature", "EdgeTiers")]
public sealed class EdgeTierHttpTests {
    [Fact]
    public async Task Client_denial_does_not_spend_the_organization_budget_over_real_http() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddWiaojRateLimiting(limiter => {
            limiter.AddPolicy("client", policy => policy.UseTokenBucket(1, TimeSpan.FromHours(1)));
            limiter.AddPolicy("organization", policy => policy.UseSlidingWindowLog(2, TimeSpan.FromHours(1)));
            limiter.WithAspNetCore(options => options.ResolveTiers = context => [
                new("client", context.Request.Query["client"].ToString()),
                new("organization", "org-a")
            ]);
        });

        await using WebApplication app = builder.Build();
        app.UseRouting();
        app.UseWiaojRateLimiting();
        app.MapGet("/work", () => "ok");
        await app.StartAsync(ct);

        using HttpClient client = new(new SocketsHttpHandler { UseProxy = false }) {
            BaseAddress = new Uri(Assert.Single(app.Urls))
        };
        using HttpResponseMessage first = await client.GetAsync("/work?client=a", ct);
        using HttpResponseMessage clientRejected = await client.GetAsync("/work?client=a", ct);
        using HttpResponseMessage otherClient = await client.GetAsync("/work?client=b", ct);
        using HttpResponseMessage organizationRejected = await client.GetAsync("/work?client=c", ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, clientRejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, otherClient.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, organizationRejected.StatusCode);
        Assert.NotNull(organizationRejected.Headers.RetryAfter);
        Assert.Equal("application/problem+json", clientRejected.Content.Headers.ContentType?.MediaType);
        Assert.Equal("application/problem+json", organizationRejected.Content.Headers.ContentType?.MediaType);
        Assert.True(organizationRejected.Headers.CacheControl?.NoStore);

    }
}
