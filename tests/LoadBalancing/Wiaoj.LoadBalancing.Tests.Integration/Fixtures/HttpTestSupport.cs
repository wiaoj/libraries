using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;

namespace Wiaoj.LoadBalancing.Tests.Integration.Fixtures;

internal static class HttpTestSupport {
    internal static LoadBalancer<Uri> CreateBalancer(Uri endpoint) =>
        new([new(EndpointId.From("test"), endpoint)], new RoundRobinPolicy<Uri>());

    internal static LoadBalancedHttpMessageHandler CreateHandler(LoadBalancer<Uri> balancer) =>
        new(balancer) { InnerHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false } };

    internal sealed class NeverSendHandler : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Invalid endpoints must be rejected before sending.");
    }
}
