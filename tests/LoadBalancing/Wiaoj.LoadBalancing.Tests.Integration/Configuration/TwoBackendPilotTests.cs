using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.LoadBalancing.Tests.Integration.Fixtures;
using Wiaoj.Net;
using Xunit;
using RetryAfter = Wiaoj.Http.RetryAfter;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

public sealed class TwoBackendPilotTests {
    private static readonly EndpointId First = EndpointId.From("first");
    private static readonly EndpointId Second = EndpointId.From("second");

    [Fact]
    public async Task TwoOwnedBackendsShareTransportPolicyAndDistinguishQuotaFromNoRoute() {
        var token = TestContext.Current.CancellationToken;
        int firstCalls = 0, secondCalls = 0;
        await using var first = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref firstCalls);
            return context.Response.WriteAsync("first", context.RequestAborted);
        });
        await using var second = await LoopbackBackend.StartAsync(context => {
            Interlocked.Increment(ref secondCalls);
            return context.Response.WriteAsync("second", context.RequestAborted);
        });

        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddPool<Uri>([new(First, first.Address), new(Second, second.Address)],
                _ => new RoundRobinPolicy<Uri>());
            lb.AddEndpointRateLimiting<Uri>(1, TimeSpan.FromHours(1));
        });
        // Explicitly only this local address and the two owned backend ports; no proxy, redirect or cookies.
        services.AddHttpClient("owned-pilot", client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler {
                UseProxy = false, UseCookies = false, AllowAutoRedirect = false
            })
            .AddOutboundNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
                AllowedScopes = new HashSet<IPAddressScope>(),
                AllowedNetworks = [IPNetwork.Parse("127.0.0.1/32")],
                AllowedPorts = new HashSet<int> { first.Address.Port, second.Address.Port }
            });
        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("owned-pilot");
        var quota = provider.GetRequiredService<IEndpointRateLimitedLoadBalancer<Uri>>();
        var pool = provider.GetRequiredService<IEndpointPool<Uri>>();

        using var one = await SendOnceAsync(client, quota, token);
        using var two = await SendOnceAsync(client, quota, token);
        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal(HttpStatusCode.OK, two.StatusCode);
        string[] bodies = [await one.Content.ReadAsStringAsync(token), await two.Content.ReadAsStringAsync(token)];
        Assert.Equal(new[] { "first", "second" }, bodies.OrderBy(body => body, StringComparer.Ordinal));

        using var overQuota = await SendOnceAsync(client, quota, token);
        Assert.Equal(HttpStatusCode.TooManyRequests, overQuota.StatusCode);
        Assert.True(RetryAfter.GetDelay(overQuota.Headers, TimeProvider.System) > TimeSpan.Zero);

        Assert.True(pool.SetEnabled(First, false));
        Assert.True(pool.SetEnabled(Second, false));
        using var noRoute = await SendOnceAsync(client, quota, token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, noRoute.StatusCode);
        Assert.Null(RetryAfter.GetDelay(noRoute.Headers, TimeProvider.System));
        Assert.Equal(1, Volatile.Read(ref firstCalls));
        Assert.Equal(1, Volatile.Read(ref secondCalls));
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    // This is opt-in composition, not another balancer or retry engine. The caller owns the outer
    // operation deadline, cancellation, any Resilience policy and any endpoint-specific HTTP mapping.
    private static async Task<HttpResponseMessage> SendOnceAsync(HttpClient client,
        IEndpointRateLimitedLoadBalancer<Uri> quota, CancellationToken cancellationToken) {
        var result = await quota.AcquireAsync(default, cancellationToken);
        using var lease = result.Lease;
        cancellationToken.ThrowIfCancellationRequested();
        if(result.Outcome == EndpointQuotaOutcome.QuotaDenied) {
            var rejected = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            if(result.RetryAfter is { } delay)
                rejected.Headers.RetryAfter = new RetryConditionHeaderValue(
                    TimeSpan.FromSeconds(RetryAfter.ToDeltaSeconds(delay)));
            return rejected;
        }
        if(result.Outcome == EndpointQuotaOutcome.NoEligibleEndpoint)
            return new(HttpStatusCode.ServiceUnavailable);
        if(lease is null)
            throw new InvalidOperationException("Admitted acquisition did not return its lease.");

        return await client.GetAsync(new Uri(lease.Endpoint, "work"),
            HttpCompletionOption.ResponseContentRead, cancellationToken);
    }
}
