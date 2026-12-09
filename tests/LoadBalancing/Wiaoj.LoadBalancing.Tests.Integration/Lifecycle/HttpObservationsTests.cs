using System.Diagnostics.CodeAnalysis;
using System.Net;
using Microsoft.AspNetCore.Http;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Lifecycle;

[Trait("Category", "Lifecycle")]
public sealed class HttpObservationsTests {
    [Theory]
    [InlineData(HttpStatusCode.OK, EndpointObservation.Responded)]
    [InlineData(HttpStatusCode.NotFound, EndpointObservation.Responded)]
    [InlineData(HttpStatusCode.TooManyRequests, EndpointObservation.Responded)]
    [InlineData((HttpStatusCode)499, EndpointObservation.Responded)]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    [InlineData(HttpStatusCode.NotImplemented, null)]
    [InlineData(HttpStatusCode.BadGateway, EndpointObservation.BackendFailure)]
    [InlineData(HttpStatusCode.ServiceUnavailable, EndpointObservation.BackendFailure)]
    [InlineData(HttpStatusCode.GatewayTimeout, EndpointObservation.BackendFailure)]
    public async Task ResponseHeaders_OnlySupportedOutcomesAreRecorded(HttpStatusCode status, EndpointObservation? expected) {
        var observation = new ObservationBalancer();
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/route");
        using var invoker = CreateInvoker(observation, _ => Task.FromResult(new HttpResponseMessage(status)));

        using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, observation.Last);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(0, observation.InFlight);
    }

    [Fact]
    public async Task TooManyRequests_PreservesRetryAfterAndKeepsBackendEligible() {
        await using LoopbackBackend backend = await LoopbackBackend.StartAsync(static context => {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = "11";
            return context.Response.WriteAsync("wait");
        });
        EndpointPool<Uri> pool = new([new(EndpointId.From("only"), backend.Address)], new EndpointPoolOptions {
            PassiveHealth = new PassiveHealthOptions { FailureThreshold = 1, Cooldown = TimeSpan.FromMinutes(1) }
        });
        LoadBalancer<Uri> balancer = new(pool, new RoundRobinPolicy<Uri>());
        using HttpClient client = new(HttpTestSupport.CreateHandler(balancer));

        for(int i = 0; i < 2; i++) {
            using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/route");
            using HttpResponseMessage response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Equal(TimeSpan.FromSeconds(11), response.Headers.RetryAfter?.Delta);
            Assert.Equal("wait", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.True(request.TryGetSelectedEndpointId(out var endpoint));
            Assert.Equal(EndpointId.From("only"), endpoint);
        }
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ResponseHeaders_CancellationBeforeObservationSkipsRecording(HttpStatusCode status) {
        var observation = new ObservationBalancer();
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/route");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var invoker = CreateInvoker(observation, _ => {
            cancellation.Cancel();
            return Task.FromResult(new HttpResponseMessage(status));
        });

        using var response = await invoker.SendAsync(request, cancellation.Token);

        Assert.Null(observation.Last);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(0, observation.InFlight);
    }

    [Theory]
    [InlineData(HttpRequestError.ConnectionError, false, EndpointObservation.BackendFailure)]
    [InlineData(HttpRequestError.ConnectionError, true, null)]
    [InlineData(HttpRequestError.ConfigurationLimitExceeded, false, null)]
    public async Task SendException_OnlyNonCancelledConnectionErrorsAreRecorded(
        HttpRequestError error, bool cancel, EndpointObservation? expected) {
        var observation = new ObservationBalancer();
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/route");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var invoker = CreateInvoker(observation, _ => {
            if(cancel)
                cancellation.Cancel();
            return Task.FromException<HttpResponseMessage>(new HttpRequestException(error));
        });

        await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(request, cancellation.Token));

        Assert.Equal(expected, observation.Last);
        Assert.Equal(0, observation.InFlight);
    }

    private static HttpMessageInvoker CreateInvoker(ObservationBalancer balancer, Func<CancellationToken, Task<HttpResponseMessage>> send) =>
        new(new LoadBalancedHttpMessageHandler(balancer) { InnerHandler = new SyntheticHandler(send) });

    private sealed class SyntheticHandler(Func<CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(cancellationToken);
    }

    private sealed class ObservationBalancer : ILoadBalancer<Uri> {
        private readonly LoadBalancer<Uri> _inner =
            new([new(EndpointId.From("backend"), new Uri("http://127.0.0.1/"))], new RoundRobinPolicy<Uri>());
        public string PolicyName => _inner.PolicyName;
        public EndpointObservation? Last { get; private set; }
        public int InFlight => Assert.Single(_inner.Endpoints).InFlight;

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            if(!_inner.TryAcquire(in context, out var owned)) {
                lease = null;
                return false;
            }

            lease = new ObservationLease(this, owned);
            return true;
        }

        public bool TryAcquireExcluding(in LoadBalancingContext context, IReadOnlySet<EndpointId> excluded, [NotNullWhen(true)] out ILoadBalancerLease<Uri>? lease) {
            if(!_inner.TryAcquireExcluding(in context, excluded, out var owned)) {
                lease = null;
                return false;
            }

            lease = new ObservationLease(this, owned);
            return true;
        }

        private sealed class ObservationLease(ObservationBalancer owner, ILoadBalancerLease<Uri> inner)
            : ILoadBalancerLease<Uri>, IEndpointObservation {
            public EndpointId EndpointId => inner.EndpointId;
            public Uri Endpoint => inner.Endpoint;
            public IEndpointState<Uri> State => inner.State;
            public TimeSpan Complete() => inner.Complete();
            public void Dispose() => inner.Dispose();

            public bool TryRecord(EndpointObservation outcome) {
                Assert.Null(owner.Last);
                Assert.Equal(1, owner.InFlight);
                owner.Last = outcome;
                return true;
            }
        }
    }
}
