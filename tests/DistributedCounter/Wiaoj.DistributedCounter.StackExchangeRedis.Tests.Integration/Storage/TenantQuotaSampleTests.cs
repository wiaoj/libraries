using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.Redis;
using Wiaoj.RateLimiting;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

public sealed class TenantQuotaSampleTests {
    [Fact]
    public async Task Two_hosts_share_tenant_quota_but_not_local_burst_and_fail_closed_on_unknown_result() {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        CancellationToken ct = deadline.Token;

        await using RedisContainer redis = new RedisBuilder("redis:7-alpine").Build();
        await redis.StartAsync(ct);
        var a = CreateHost(redis.GetConnectionString(), localLimit: 2, loseFirstCharlieResponse: false);
        var b = CreateHost(redis.GetConnectionString(), localLimit: 5, loseFirstCharlieResponse: true);
        await using WebApplication appA = a.App;
        await using WebApplication appB = b.App;
        await appA.StartAsync(ct);
        await appB.StartAsync(ct);
        using HttpClient clientA = appA.GetTestClient();
        using HttpClient clientB = appB.GetTestClient();

        // Each app is constructed with its own service provider, burst bucket, and Redis connection.
        a.Probe.Tenant = b.Probe.Tenant = "alice";
        await Expect(clientA, HttpStatusCode.OK, "allowed", ct);
        await Expect(clientB, HttpStatusCode.OK, "allowed", ct);
        await Expect(clientA, HttpStatusCode.TooManyRequests, "shared-quota", ct, retry: true);
        Assert.Equal(2, a.Probe.QuotaCalls);
        Assert.Equal(1, b.Probe.QuotaCalls);

        // Shared denial spent A's second local token; even a new tenant can't reach Redis on A.
        a.Probe.Tenant = b.Probe.Tenant = "bob";
        await Expect(clientA, HttpStatusCode.TooManyRequests, "local-burst", ct);
        Assert.Equal(2, a.Probe.QuotaCalls);
        await Expect(clientB, HttpStatusCode.OK, "allowed", ct);

        b.Probe.Tenant = "charlie";
        // The controlled fixture loses an acknowledgement AFTER a real Redis permit committed.
        await Expect(clientB, HttpStatusCode.ServiceUnavailable, "shared-quota-unavailable", ct, retry: false);
        Assert.Equal(3, b.Probe.QuotaCalls);
        await Expect(clientB, HttpStatusCode.OK, "allowed", ct);
        await Expect(clientB, HttpStatusCode.TooManyRequests, "shared-quota", ct, retry: true);
        Assert.Equal(5, b.Probe.QuotaCalls);
        b.Probe.Tenant = "dana";
        await Expect(clientB, HttpStatusCode.TooManyRequests, "local-burst", ct);
        Assert.Equal(5, b.Probe.QuotaCalls);
    }

    private static (WebApplication App, Probe Probe) CreateHost(string redis, int localLimit, bool loseFirstCharlieResponse) {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var probe = new Probe();
        TenantQuotaSample.Configure(builder, redis, localLimit: localLimit, autoReplenish: false);
        builder.Services.AddSingleton<IRateLimitAlgorithm>(sp =>
            new ProbedQuota(sp.GetRequiredService<FixedWindowRateLimiter>(), probe, loseFirstCharlieResponse));
        WebApplication app = builder.Build();
        TenantQuotaSample.Map(app, _ => probe.Tenant);
        return (app, probe);
    }

    private static async Task Expect(HttpClient client, HttpStatusCode status, string outcome, CancellationToken ct,
        bool? retry = null) {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/tenant-quota");
        request.Headers.Add("X-Tenant-Key", "ignored-untrusted-value");
        using HttpResponseMessage response = await client.SendAsync(request, ct);
        Assert.Equal(status, response.StatusCode);
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(outcome, body.GetProperty("outcome").GetString());
        if(retry is { } hasRetryAfter)
            Assert.Equal(hasRetryAfter, response.Headers.RetryAfter is not null);
    }

    private sealed class Probe {
        private int _quotaCalls;
        internal int QuotaCalls => Volatile.Read(ref _quotaCalls);
        internal string? Tenant { get; set; }
        internal void RecordQuotaCall() => Interlocked.Increment(ref _quotaCalls);
    }

    private sealed class ProbedQuota(IRateLimitAlgorithm actual, Probe probe, bool loseFirstCharlieResponse) : IRateLimitAlgorithm {
        private int _lostResponse;

        public async ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) {
            probe.RecordQuotaCall();
            RateLimitDecision decision = await actual.TryAcquireAsync(key, cost, cancellationToken);
            if(loseFirstCharlieResponse && key == "charlie" && Interlocked.Exchange(ref _lostResponse, 1) == 0) {
                Assert.True(decision.IsAllowed);
                throw new TimeoutException("The test discarded the reply after the shared permit was spent.");
            }
            return decision;
        }
    }
}
