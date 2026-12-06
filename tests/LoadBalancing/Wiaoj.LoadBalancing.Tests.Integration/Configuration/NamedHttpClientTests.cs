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
        const string otherClientName = "catalog-with-options";
        var poolKey = Guid.NewGuid();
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
            .AddLoadBalancedHandler(poolKey);

        int contextCalls = 0;
        services.AddHttpClient(otherClientName, client => client.BaseAddress = new Uri("http://catalog.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false
            })
            .AddLoadBalancedHandler(poolKey, new LoadBalancedHttpOptions {
                ContextFactory = _ => {
                    Interlocked.Increment(ref contextCalls);
                    return default;
                }
            });

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        using var client = factory.CreateClient(clientName);
        using var otherClient = factory.CreateClient(otherClientName);
        Assert.Equal("a:/items", await client.GetStringAsync("items", cancellationToken));
        Assert.Equal("b:/items", await otherClient.GetStringAsync("items", cancellationToken));
        Assert.Equal(1, contextCalls);
        var pool = provider.GetRequiredKeyedService<IEndpointPool<Uri>>(poolKey);
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task TypedFactoryClientUsesTheKeyedPool() {
        const string poolKey = "typed-catalog-backends";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var backend = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("typed:" + context.Request.Path, context.RequestAborted));
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb =>
            lb.AddKeyedPool<Uri>(poolKey, [new(EndpointId.From("typed"), backend.Address)],
                _ => new RoundRobinPolicy<Uri>()));
        services.AddHttpClient<CatalogClient>(client => client.BaseAddress = new Uri("http://catalog.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false
            })
            .AddLoadBalancedHandler(poolKey);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        using var client = scope.ServiceProvider.GetRequiredService<CatalogClient>();
        Assert.Equal("typed:/items", await client.GetItemsAsync(cancellationToken));
    }

    [Fact]
    public void MissingPoolKeyFailsWhenFactoryCreatesThePipeline() {
        const string clientName = "catalog-without-pool";
        var services = new ServiceCollection();
        services.AddHttpClient(clientName).AddLoadBalancedHandler("not-registered");

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient(clientName));
    }

    [Fact]
    public async Task ParameterlessRegistrationUsesUnkeyedPoolEvenWhenAKeyedPoolExists() {
        const string poolKey = "other-catalog-backends";
        const string clientName = "unkeyed-catalog";
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var first = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("default:" + context.Request.Path, context.RequestAborted));
        await using var second = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("other:" + context.Request.Path, context.RequestAborted));
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>(poolKey, [new(EndpointId.From("other"), second.Address)],
                _ => new RoundRobinPolicy<Uri>());
            lb.AddPool<Uri>([new(EndpointId.From("default"), first.Address)],
                _ => new RoundRobinPolicy<Uri>());
        });
        services.AddHttpClient(clientName, client => client.BaseAddress = new Uri("http://catalog.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false
            })
            .AddLoadBalancedHandler();

        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        Assert.Equal("default:/items", await client.GetStringAsync("items", cancellationToken));
        var pool = provider.GetRequiredService<IEndpointPool<Uri>>();
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public void ParameterlessRegistrationDoesNotFallBackToAKeyedPool() {
        const string clientName = "catalog-without-unkeyed-pool";
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb =>
            lb.AddKeyedPool<Uri>("catalog", [new(EndpointId.From("other"), new Uri("http://catalog.invalid/"))],
                _ => new RoundRobinPolicy<Uri>()));
        services.AddHttpClient(clientName).AddLoadBalancedHandler();

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient(clientName));
    }

    public sealed class CatalogClient(HttpClient client) : IDisposable {
        public Task<string> GetItemsAsync(CancellationToken cancellationToken) =>
            client.GetStringAsync("items", cancellationToken);

        public void Dispose() => client.Dispose();
    }
}
