using System.Net;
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

    [Fact]
    public async Task TwoNamedClientsWithOverlappingEndpointIdsCannotBypassMandatoryAdmissionOrBlockEachOther() {
        const string leftKey = "left-protected";
        const string rightKey = "right-protected";
        var shared = EndpointId.From("shared");
        var leftUri = new Uri("http://left.invalid/");
        var rightUri = new Uri("http://right.invalid/");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>(leftKey, pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(shared, leftUri);
            });
            lb.AddKeyedPool<Uri>(rightKey, pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(shared, rightUri);
            });
        });
        services.AddHttpClient("left-client", client => client.BaseAddress = new Uri("http://logical.invalid/"))
            .AddLoadBalancedHandler(leftKey);
        services.AddHttpClient("right-client", client => client.BaseAddress = new Uri("http://logical.invalid/"))
            .AddLoadBalancedHandler(rightKey);

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        using var leftClient = factory.CreateClient("left-client");
        using var rightClient = factory.CreateClient("right-client");

        // Both the raw selector and the configured handler are refused; neither reaches the transport.
        var leftRaw = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<Uri>>(leftKey);
        Assert.False(leftRaw.TryAcquire(default, out _, out var refusal));
        Assert.Equal(LoadBalancingDecisionReason.ExternalCapacityRequired, refusal.Reason);
        await Assert.ThrowsAsync<HttpRequestException>(() => leftClient.GetAsync("items", cancellationToken));
        await Assert.ThrowsAsync<HttpRequestException>(() => rightClient.GetAsync("items", cancellationToken));

        // A refusal in one pool's authority does not consume or block the other pool's admission.
        var leftPool = provider.GetRequiredKeyedService<EndpointPool<Uri>>(leftKey);
        var rightPool = provider.GetRequiredKeyedService<EndpointPool<Uri>>(rightKey);
        var leftAsync = new AsyncLoadBalancer<Uri>(leftPool, new RoundRobinPolicy<Uri>(),
            new LoadBalancingPoolId("left"), new RefusingAuthority());
        var rightAsync = new AsyncLoadBalancer<Uri>(rightPool, new RoundRobinPolicy<Uri>(),
            new LoadBalancingPoolId("right"), new GrantingAuthority());
        var leftDenied = await leftAsync.AcquireAsync(default, new("left-attempt"), cancellationToken);
        Assert.Equal(EndpointLeaseRejectionReason.Unavailable,
            Assert.IsType<EndpointLeaseRejected>(leftDenied.Value).Reason);
        var rightAdmission = await rightAsync.AcquireAsync(default, new("right-attempt"), cancellationToken);
        var rightGrant = Assert.IsType<EndpointLeaseGranted<Uri>>(rightAdmission.Value);
        await using(rightGrant.Lease) {
            Assert.Equal(rightUri, rightGrant.Lease.Endpoint);
            Assert.Equal(shared, rightGrant.Lease.EndpointId);
            Assert.Equal(1, Assert.Single(rightPool.Endpoints).InFlight);
        }
        Assert.Equal(0, Assert.Single(rightPool.Endpoints).InFlight);
        Assert.Equal(0, Assert.Single(leftPool.Endpoints).InFlight);
    }

    [Fact]
    public async Task ComposingLoadBalancingAndHttpRetryOwnersIsRejectedBeforeDispatch() {
        const string admittedKey = "admitted-retry-pool";
        const string composedKey = "composed-retry-pool";
        var shared = EndpointId.From("shared");
        var admittedUri = new Uri("http://admitted.invalid/");
        var composedUri = new Uri("http://composed.invalid/");
        var admittedTransport = new CountingTransport(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var composedTransport = new CountingTransport();
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>(admittedKey, pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(shared, admittedUri);
                pool.AddEndpoint(EndpointId.From("shared-next"), admittedUri);
            });
            lb.AddKeyedPool<Uri>(composedKey, pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(shared, composedUri);
            });
        });
        services.AddKeyedSingleton<IAsyncLoadBalancer<Uri>>(admittedKey, (provider, key) =>
            new AsyncLoadBalancer<Uri>(provider.GetRequiredKeyedService<EndpointPool<Uri>>(key),
                new RoundRobinPolicy<Uri>(), new LoadBalancingPoolId(admittedKey), new GrantingAuthority()));
        services.AddKeyedSingleton<IAsyncLoadBalancer<Uri>>(composedKey, (provider, key) =>
            new AsyncLoadBalancer<Uri>(provider.GetRequiredKeyedService<EndpointPool<Uri>>(key),
                new RoundRobinPolicy<Uri>(), new LoadBalancingPoolId(composedKey), new GrantingAuthority()));
        var retry = new LoadBalancingRetryPolicy<HttpResponseMessage>(2, TimeSpan.Zero,
            static (result, _) => result.Value.StatusCode == HttpStatusCode.TooManyRequests);
        services.AddHttpClient("admitted-client", client => client.BaseAddress = new Uri("http://logical.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => admittedTransport)
            .AddLoadBalancedAsyncHandler(admittedKey, new LoadBalancedHttpOptions { RetryPolicy = retry })
            .RequireSingleWiaojRetryOwner();
        services.AddHttpClient("composed-client", client => client.BaseAddress = new Uri("http://logical.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => composedTransport)
            .AddLoadBalancedAsyncHandler(composedKey, new LoadBalancedHttpOptions { RetryPolicy = retry })
            .AddWiaojRetryHandler()
            .RequireSingleWiaojRetryOwner();

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        using var admitted = factory.CreateClient("admitted-client");
        using var admittedResponse = await admitted.GetAsync("/items", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, admittedResponse.StatusCode);
        Assert.Equal(2, admittedTransport.Calls);

        using var composed = factory.CreateClient("composed-client");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            composed.GetAsync("/items", cancellationToken));
        Assert.Contains("more than one active Wiaoj retry layer", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, composedTransport.Calls);
        Assert.Contains(shared, provider.GetRequiredKeyedService<IEndpointPool<Uri>>(admittedKey).Endpoints.Select(endpoint => endpoint.Id));
        Assert.Equal(shared, Assert.Single(provider.GetRequiredKeyedService<IEndpointPool<Uri>>(composedKey).Endpoints).Id);
    }

    private sealed class CountingTransport(params HttpStatusCode[] statuses) : HttpMessageHandler {
        private int _index;
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) {
            Calls++;
            HttpStatusCode status = statuses.Length == 0
                ? HttpStatusCode.OK
                : statuses[Math.Min(_index++, statuses.Length - 1)];
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    private sealed class RefusingAuthority : ILoadBalancingCapacityProvider {
        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(LoadBalancingCapacityResult.Unavailable);
        }
    }

    private sealed class GrantingAuthority : ILoadBalancingCapacityProvider {
        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(LoadBalancingCapacityResult.Granted(new Permit()));
        }

        private sealed class Permit : IAsyncDisposable {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    public sealed class CatalogClient(HttpClient client) : IDisposable {
        public Task<string> GetItemsAsync(CancellationToken cancellationToken) =>
            client.GetStringAsync("items", cancellationToken);

        public void Dispose() => client.Dispose();
    }
}
