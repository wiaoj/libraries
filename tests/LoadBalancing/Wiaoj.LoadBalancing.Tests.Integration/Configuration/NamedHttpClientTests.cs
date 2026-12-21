using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

public sealed class NamedHttpClientTests {
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(5);
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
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

    [Fact]
    public async Task RetryableResponseFollowedByAdmissionDenialReportsTheDenialInsteadOfTheEarlierResponse() {
        const string key = "single-retry-pool";
        var shared = EndpointId.From("shared");
        var transport = new CountingTransport(HttpStatusCode.ServiceUnavailable);
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => lb.AddKeyedPool<Uri>(key, pool => {
            pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
            pool.AddEndpoint(shared, new Uri("http://single.invalid/"));
        }));
        services.AddKeyedSingleton<IAsyncLoadBalancer<Uri>>(key, (provider, serviceKey) =>
            new AsyncLoadBalancer<Uri>(provider.GetRequiredKeyedService<EndpointPool<Uri>>(serviceKey),
                new RoundRobinPolicy<Uri>(), new LoadBalancingPoolId(key), new GrantingAuthority()));
        services.AddHttpClient("single-retry-client", client => client.BaseAddress = new Uri("http://logical.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => transport)
            .AddLoadBalancedAsyncHandler(key, new LoadBalancedHttpOptions {
                RetryPolicy = new LoadBalancingRetryPolicy<HttpResponseMessage>(2, TimeSpan.Zero,
                    static (result, _) => result.Value.StatusCode == HttpStatusCode.ServiceUnavailable)
            });

        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("single-retry-client");
        var error = await Assert.ThrowsAsync<LoadBalancingHttpExecutionException>(() =>
            client.GetAsync("/items", TestContext.Current.CancellationToken));

        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, error.Status);
        Assert.Equal(EndpointLeaseRejectionReason.NoEligibleEndpoint, error.AdmissionDenial);
        Assert.Equal(1, transport.Calls);
    }

    [Theory]
    [InlineData("POST", false, 2)]
    [InlineData("GET", true, 2)]
    [InlineData("GET", false, 1)]
    public async Task ExecutorRetryReplaysOnlyAContentFreeReadWhilePolicyAllows(
        string method, bool hasContent, int maxAttempts) {
        var transport = new CountingTransport(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var retry = new LoadBalancingRetryPolicy<HttpResponseMessage>(maxAttempts, TimeSpan.Zero,
            static (result, _) => result.Value.StatusCode == HttpStatusCode.TooManyRequests);
        using var provider = BuildAsyncClient("attempt-pool", transport,
            new LoadBalancedHttpOptions { RetryPolicy = retry }, out var client);
        using(client)
        using(var request = new HttpRequestMessage(new HttpMethod(method), "/items")) {
            if(hasContent)
                request.Content = new StringContent("payload");
            using var response = await client.SendAsync(request, Cancellation);
        }

        bool replayed = method == "GET" && !hasContent && maxAttempts > 1;
        Assert.Equal(replayed ? 2 : 1, transport.Calls);
    }

    [Fact]
    public async Task LateResponseAfterDeadlineIsDisposedAndReleasesPermit() {
        var clock = new FakeTimeProvider();
        var transport = new HeldTransport();
        var authority = new CountingAuthority();
        using var provider = BuildAsyncClient("late-pool", transport,
            new LoadBalancedHttpOptions { ExecutionTimeout = TimeSpan.FromSeconds(5) },
            out var client, clock, authority);
        using(client) {
            var pending = client.GetAsync("/items", Cancellation);
            await transport.Entered.Task.WaitAsync(TestGuard, Cancellation);
            clock.Advance(TimeSpan.FromSeconds(5));
            var error = await Assert.ThrowsAsync<LoadBalancingHttpExecutionException>(() => pending);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, error.Status);
            Assert.Null(error.AdmissionDenial);

            var content = new TrackingContent();
            transport.Complete(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            await content.Disposed.Task.WaitAsync(TestGuard, Cancellation);
            var pool = provider.GetRequiredKeyedService<EndpointPool<Uri>>("late-pool");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
            timeout.CancelAfter(TestGuard);
            foreach(var endpoint in pool.Endpoints)
                Assert.True(await pool.DrainAsync(endpoint.Id, timeout.Token));
            Assert.Equal(0, authority.Active);
        }
    }

    [Fact]
    public async Task UnkeyedAsyncOverloadResolvesTheUnkeyedSelector() {
        var transport = new CountingTransport();
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => lb.AddPool<Uri>(pool => {
            pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
            pool.AddEndpoint("shared", new Uri("http://unkeyed.invalid/"));
        }));
        services.AddSingleton<IAsyncLoadBalancer<Uri>>(provider =>
            new AsyncLoadBalancer<Uri>(provider.GetRequiredService<EndpointPool<Uri>>(),
                new RoundRobinPolicy<Uri>(), new LoadBalancingPoolId("unkeyed"), new GrantingAuthority()));
        services.AddHttpClient("unkeyed-client", client => client.BaseAddress = new Uri("http://logical.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => transport)
            .AddLoadBalancedAsyncHandler(new LoadBalancedHttpOptions());
        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("unkeyed-client");

        using var response = await client.GetAsync("/items", Cancellation);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, transport.Calls);
        Assert.Equal(0, Assert.Single(provider.GetRequiredService<IEndpointPool<Uri>>().Endpoints).InFlight);
    }

    [Fact]
    public async Task AsyncAdmissionResolvesTheRequestUriAgainstTheSelectedBackend() {
        var transport = new CountingTransport();
        using var provider = BuildAsyncClient("uri-pool", transport, new LoadBalancedHttpOptions(), out var client);
        using(client) {
            using var response = await client.GetAsync("/items?filter=1", Cancellation);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("http://first.invalid/items?filter=1",
                Assert.Single(transport.RequestUris).AbsoluteUri);
        }
    }

    [Fact]
    public async Task RetryPathAcquiresAndReleasesOneLeasePerAttempt() {
        var transport = new CountingTransport(HttpStatusCode.TooManyRequests, HttpStatusCode.OK);
        var authority = new CountingAuthority();
        var retry = new LoadBalancingRetryPolicy<HttpResponseMessage>(2, TimeSpan.Zero,
            static (result, _) => result.Value.StatusCode == HttpStatusCode.TooManyRequests);
        using var provider = BuildAsyncClient("lease-count-pool", transport,
            new LoadBalancedHttpOptions { RetryPolicy = retry }, out var client, authority: authority);
        using(client) {
            using var response = await client.GetAsync("/items", Cancellation);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(2, transport.Calls);
        Assert.Equal(2, authority.Grants);
        Assert.Equal(2, authority.Releases);
        Assert.Equal(0, authority.Active);
        Assert.All(provider.GetRequiredKeyedService<EndpointPool<Uri>>("lease-count-pool").Endpoints,
            endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task TwoNamedQuotaPoolsWithOverlappingEndpointIdsKeepLoopbackIsolation() {
        await using var leftBackend = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("left", context.RequestAborted));
        await using var rightBackend = await LoopbackBackend.StartAsync(context =>
            context.Response.WriteAsync("right", context.RequestAborted));
        var shared = EndpointId.From("shared");
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>("left", [new(shared, leftBackend.Address)], _ => new RoundRobinPolicy<Uri>());
            lb.AddKeyedPool<Uri>("right", [new(shared, rightBackend.Address)], _ => new RoundRobinPolicy<Uri>());
            lb.AddKeyedEndpointRateLimiting<Uri>("left", 1, TimeSpan.FromHours(1));
            lb.AddKeyedEndpointRateLimiting<Uri>("right", 1, TimeSpan.FromHours(1));
        });
        using var provider = services.BuildServiceProvider();
        var leftQuota = provider.GetRequiredKeyedService<IEndpointRateLimitedLoadBalancer<Uri>>("left");
        var rightQuota = provider.GetRequiredKeyedService<IEndpointRateLimitedLoadBalancer<Uri>>("right");
        using var transport = new HttpClient();

        using(var left = (await leftQuota.AcquireAsync(default, Cancellation)).Lease)
            Assert.Equal("left", await transport.GetStringAsync(left!.Endpoint, Cancellation));
        var denied = await leftQuota.AcquireAsync(default, Cancellation);
        Assert.Equal(EndpointQuotaOutcome.QuotaDenied, denied.Outcome);
        Assert.Null(denied.Lease);
        using(var right = (await rightQuota.AcquireAsync(default, Cancellation)).Lease)
            Assert.Equal("right", await transport.GetStringAsync(right!.Endpoint, Cancellation));

        Assert.All(provider.GetRequiredKeyedService<EndpointPool<Uri>>("left").Endpoints,
            endpoint => Assert.Equal(0, endpoint.InFlight));
        Assert.All(provider.GetRequiredKeyedService<EndpointPool<Uri>>("right").Endpoints,
            endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    private static ServiceProvider BuildAsyncClient(string key, HttpMessageHandler transport,
        LoadBalancedHttpOptions options, out HttpClient client, TimeProvider? clock = null,
        ILoadBalancingCapacityProvider? authority = null) {
        var services = new ServiceCollection();
        if(clock is not null)
            services.AddSingleton(clock);
        services.AddLoadBalancing(lb => lb.AddKeyedPool<Uri>(key, pool => {
            pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
            pool.AddEndpoint(EndpointId.From("shared"), new Uri("http://first.invalid/"));
            pool.AddEndpoint(EndpointId.From("shared-next"), new Uri("http://second.invalid/"));
        }));
        services.AddKeyedSingleton<IAsyncLoadBalancer<Uri>>(key, (provider, serviceKey) =>
            new AsyncLoadBalancer<Uri>(provider.GetRequiredKeyedService<EndpointPool<Uri>>(serviceKey),
                new RoundRobinPolicy<Uri>(), new LoadBalancingPoolId(key), authority ?? new GrantingAuthority()));
        services.AddHttpClient(key, http => http.BaseAddress = new Uri("http://logical.invalid/"))
            .ConfigurePrimaryHttpMessageHandler(() => transport)
            .AddLoadBalancedAsyncHandler(key, options);
        var provider = services.BuildServiceProvider();
        client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(key);
        return provider;
    }

    private sealed class HeldTransport : HttpMessageHandler {
        private readonly TaskCompletionSource<HttpResponseMessage> _response =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Complete(HttpResponseMessage response) => _response.TrySetResult(response);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) {
            Entered.TrySetResult();
            return _response.Task;
        }
    }

    private sealed class TrackingContent : HttpContent {
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;
        protected override bool TryComputeLength(out long length) {
            length = 0;
            return true;
        }
        protected override void Dispose(bool disposing) {
            if(disposing)
                Disposed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    private sealed class CountingAuthority : ILoadBalancingCapacityProvider {
        private int _active;
        private int _grants;
        private int _releases;
        public int Active => Volatile.Read(ref _active);
        public int Grants => Volatile.Read(ref _grants);
        public int Releases => Volatile.Read(ref _releases);
        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref _active);
            Interlocked.Increment(ref _grants);
            return ValueTask.FromResult(LoadBalancingCapacityResult.Granted(new Permit(this)));
        }

        private sealed class Permit(CountingAuthority owner) : IAsyncDisposable {
            public ValueTask DisposeAsync() {
                Interlocked.Decrement(ref owner._active);
                Interlocked.Increment(ref owner._releases);
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class CountingTransport(params HttpStatusCode[] statuses) : HttpMessageHandler {
        private int _index;
        public int Calls { get; private set; }
        public List<Uri> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) {
            Calls++;
            RequestUris.Add(request.RequestUri!);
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
