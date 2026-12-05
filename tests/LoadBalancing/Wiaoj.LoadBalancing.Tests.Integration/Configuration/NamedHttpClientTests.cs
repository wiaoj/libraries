using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

public sealed class NamedHttpClientTests {
    [Fact]
    public async Task NamedFactoryClientUsesItsKeyedPoolAndReleasesBothLeases() {
        const string clientName = "catalog";
        const string poolKey = "catalog-backends";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var first = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("a:" + context.Request.Path, context.RequestAborted));
        await using var second = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("b:" + context.Request.Path, context.RequestAborted));
        Uri firstAddress = first.Address;
        Uri secondAddress = second.Address;
        var services = new ServiceCollection();

        services.AddLoadBalancing(lb =>
            lb.AddKeyedPool<Uri>(
                poolKey,
                [new(EndpointId.From("catalog-a"), firstAddress), new(EndpointId.From("catalog-b"), secondAddress)],
                _ => new RoundRobinPolicy<Uri>()));

        services.AddHttpClient(clientName, client => client.BaseAddress = new Uri("http://catalog.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false
            })
            .AddHttpMessageHandler(provider =>
                new LoadBalancedHttpMessageHandler(provider.GetRequiredKeyedService<ILoadBalancer<Uri>>(poolKey)));

        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        Assert.Equal("a:/items", await client.GetStringAsync("items", cancellationToken));
        Assert.Equal("b:/items", await client.GetStringAsync("items", cancellationToken));
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>(poolKey);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }
}
