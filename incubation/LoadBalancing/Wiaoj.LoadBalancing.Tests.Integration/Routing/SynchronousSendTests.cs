using Wiaoj.LoadBalancing.Http;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Integration.Fixtures.HttpTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Integration.Routing;

[Trait("Category", "Routing")]
public sealed class SynchronousSendTests {
    [Fact]
    public void Send_RejectsSyncBeforeInnerHandlerWithoutAcquiringLease() {
        var balancer = CreateBalancer(new Uri("http://127.0.0.1/"));
        using var invoker = new HttpMessageInvoker(new LoadBalancedHttpMessageHandler(balancer) {
            InnerHandler = new NeverSendSyncHandler()
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/original");

        Assert.Throws<NotSupportedException>(() => invoker.Send(request, TestContext.Current.CancellationToken));
        Assert.False(request.TryGetSelectedEndpointId(out _));
        Assert.Equal(0, Assert.Single(balancer.Endpoints).InFlight);
    }

    private sealed class NeverSendSyncHandler : HttpMessageHandler {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The synchronous call must not reach the inner handler.");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The synchronous call must not use the async inner handler.");
    }
}
