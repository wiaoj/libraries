using System.Net;
using Wiaoj.LoadBalancing;
using Wiaoj.LoadBalancing.Http;
using Wiaoj.LoadBalancing.Policies;

internal static class HttpEchoDemo {
    internal static async Task RunAsync(CancellationToken cancellationToken) {
        var selector = new LoadBalancer<Uri>([
            new(EndpointId.From("api-1"), new Uri("https://api-1.example.test/v1/")),
            new(EndpointId.From("api-2"), new Uri("https://api-2.example.test/v1")),
        ], new RoundRobinPolicy<Uri>());

        using var client = new HttpClient(new LoadBalancedHttpMessageHandler(selector) {
            InnerHandler = new EchoHandler()
        }) {
            BaseAddress = new Uri("https://service.example.test/")
        };

        for(int i = 0; i < 2; i++) {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/orders?limit=10");
            using var response = await client.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            if(!request.TryGetSelectedEndpointId(out EndpointId selected))
                throw new InvalidOperationException("The scenario expected a selected endpoint ID.");

            string routed = await response.Content.ReadAsStringAsync(cancellationToken);
            Console.WriteLine($"{selected}: {routed}");
            Console.WriteLine($"Original logical URI: {request.RequestUri}");
        }
    }

    // Intentionally terminates the handler chain in memory. No DNS or sockets.
    private sealed class EchoHandler : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(request.RequestUri!.AbsoluteUri)
            });
        }
    }
}
