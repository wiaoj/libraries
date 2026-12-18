using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.RateLimiting;
using Wiaoj.Security;
using Wiaoj.Security.Testing;
using Wiaoj.Serialization;
using Wiaoj.Serialization.SystemTextJson;
using Wiaoj.Webhooks.Internal;
using Wiaoj.Webhooks.Retries;
using Xunit;

namespace Wiaoj.Webhooks.Tests.Integration.RateLimiting;

[Trait("Category", "Integration")]
[Trait("Feature", "RateLimiting")]
public sealed class OrderedRateLimitingIntegrationTests {
    private const string ReceiverPolicy = "receiver";
    private const string CustomerPolicy = "customer";
    private const string CustomerKey = "trusted-customer-19";
    private const int Cost = 3;

    [Theory]
    [InlineData(ReceiverPolicy)]
    [InlineData(CustomerPolicy)]
    public async Task Denial_stops_acquisition_and_send_but_requeues_with_the_deciding_tiers_delay(string denyingPolicy) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeSecretProtector<WebhookSigningContext> protector = new();
        WebhookEndpointId endpointId = new("receiver-42");
        WebhookEndpoint endpoint = new(endpointId, new Uri("http://localhost/receive"), protector.Protect("test-secret"));
        Dictionary<WebhookEndpointId, string> trustedCustomers = new() { [endpointId] = CustomerKey };
        ConcurrentQueue<string> trace = new();
        TimeSpan retryAfter = TimeSpan.FromMilliseconds(250);
        OneDenialLimiter limiter = new(denyingPolicy, retryAfter, trace);

        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<ISerializer<WebhookSerializerKey>, SystemTextJsonSerializer<WebhookSerializerKey>>();
        builder.Services.AddSingleton<ISecretProtector<WebhookSigningContext>>(protector);
        builder.Services.AddSingleton<IWebhookEndpointResolver>(new TestEndpointResolver(endpoint));
        builder.Services.AddSingleton<IRateLimiter>(limiter);
        builder.Services.AddWiaojWebhooks(webhooks => webhooks
            .UseInMemoryTransport()
            .AllowPrivateNetworks()
            .UseExponentialBackoffRetry(new ExponentialBackoffOptions {
                MaxAttempts = 3,
                InitialDelay = TimeSpan.FromSeconds(30),
                Multiplier = 2,
                Jitter = null
            })
            .UseRateLimitingTiers(context => [
                new RateLimitTier(ReceiverPolicy, context.Endpoint.Id.Value),
                new RateLimitTier(CustomerPolicy, trustedCustomers[context.Endpoint.Id])
            ], _ => Cost));
        builder.Services.AddHttpClient<HttpWebhookSender>().ConfigurePrimaryHttpMessageHandler(services =>
            ((TestServer)services.GetRequiredService<IServer>()).CreateHandler());

        await using WebApplication app = builder.Build();
        app.MapPost("/receive", () => {
            trace.Enqueue("sent");
            return Results.Ok();
        });
        await app.StartAsync(ct);

        // This payload is intentionally unrelated to the key used for the quota; identity comes from our endpoint record.
        IWebhookDispatcher dispatcher = app.Services.GetRequiredService<IWebhookDispatcher>();
        IWebhookStore store = app.Services.GetRequiredService<IWebhookStore>();
        WebhookDeliveryHandle handle = await dispatcher.DispatchAsync(endpointId, new TestEvent("payload-customer"), ct);
        WebhookJobRecord? delivered = await JobStatusWaiter.WaitForJobStatusAsync(store, handle.JobId, WebhookJobStatus.Delivered,
            TimeSpan.FromSeconds(10), ct);

        Assert.NotNull(delivered);
        Assert.Equal(2, delivered.Attempts.Count);
        WebhookDeliveryResult.TransientFailure limited = Assert.IsType<WebhookDeliveryResult.TransientFailure>(delivered.Attempts[0].Result);
        Assert.Equal(429, limited.StatusCode);
        Assert.Equal(retryAfter, limited.RetryAfter);
        Assert.True(delivered.Attempts[1].IsSuccess);

        string receiver = $"{ReceiverPolicy}:{endpointId.Value}:{Cost}";
        string customer = $"{CustomerPolicy}:{CustomerKey}:{Cost}";
        string[] expected = denyingPolicy == ReceiverPolicy
            ? [receiver, receiver, customer, "sent"]
            : [receiver, customer, receiver, customer, "sent"];
        Assert.Equal(expected, trace.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Single_and_ordered_quota_configuration_cannot_be_combined(bool startWithTiers) {
        IWebhookBuilder builder = new ServiceCollection().AddWiaojWebhooks();
        if(startWithTiers) {
            builder.UseRateLimitingTiers(static _ => [new RateLimitTier(ReceiverPolicy, "receiver-42")]);
            Assert.Throws<InvalidOperationException>(() => builder.UseRateLimiting());
        }
        else {
            builder.UseRateLimiting();
            Assert.Throws<InvalidOperationException>(() =>
                builder.UseRateLimitingTiers(static _ => [new RateLimitTier(ReceiverPolicy, "receiver-42")]));
        }
    }

    public sealed record TestEvent(string CustomerId) : IWebhookEvent {
        public static string EventName => "test.webhook.quota";
    }

    private sealed class TestEndpointResolver(WebhookEndpoint endpoint) : IWebhookEndpointResolver {
        public ValueTask<WebhookEndpoint?> ResolveAsync(WebhookEndpointId endpointId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<WebhookEndpoint?>(endpointId == endpoint.Id ? endpoint : null);
    }

    private sealed class OneDenialLimiter(string denyingPolicy, TimeSpan retryAfter, ConcurrentQueue<string> trace) : IRateLimiter {
        private int _denials;

        public ValueTask<RateLimitDecision> TryAcquireAsync(string policyName, string key, int cost, CancellationToken cancellationToken = default) {
            trace.Enqueue($"{policyName}:{key}:{cost}");
            bool denied = policyName == denyingPolicy && Interlocked.Increment(ref this._denials) == 1;
            return ValueTask.FromResult(denied ? RateLimitDecision.Denied(RateLimitRejectionReason.QuotaExceeded, retryAfter) : RateLimitDecision.Allowed());
        }

        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The tier pipeline should not ask for a default policy.");

        public IRateLimitAlgorithm GetPolicy(string policyName) =>
            throw new InvalidOperationException("The adapter should use the Core acquisition API.");
    }
}
