using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Net;
using Wiaoj.Security;
using Wiaoj.Security.Testing;
using Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration.Infrastructure;
using Wiaoj.Webhooks.Security;
using Wiaoj.Webhooks.Testing;

namespace Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration.EfCore;

public sealed class OutboundGoldenWireTests {
    private const string SigningSecret = "owned-fixture-signing-key";
    private const string EventName = "golden.order.created";
    private const string LegacyJobId = "job_01944ba0d00070008000000000000001";
    private const string LegacyPartition = "historic-order-42";
    private const string LegacyJson = "{\r\n  \"OrderId\": \"İzmir-日本\",\r\n  \"Amount\": 42.500,\r\n  \"RetiredField\": true\r\n}\n";

    [Fact]
    public async Task StoredLegacyJsonRemainsTheSignedLoopbackBodyOnReplayAndRetryAcrossServiceProviders() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string file = Path.Join(Path.GetTempPath(), $"wiaoj-webhook-wire-{Guid.NewGuid():N}.db");
        string connectionString = $"Data Source={file};Pooling=False";
        ConcurrentQueue<Receipt> receipts = new();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
        await using WebApplication receiver = builder.Build();
        int requestCount = 0;
        receiver.MapPost("/fixture", async (HttpRequest request) => {
            using MemoryStream body = new();
            await request.Body.CopyToAsync(body, request.HttpContext.RequestAborted);
            receipts.Enqueue(new(body.ToArray(), request.ContentType, request.Headers["webhook-id"].ToString(),
                request.Headers["webhook-timestamp"].ToString(), request.Headers["webhook-signature"].ToString(),
                request.Headers["Content-Digest"].ToString()));
            return Interlocked.Increment(ref requestCount) == 1
                ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable) : Results.NoContent();
        });
        await receiver.StartAsync(ct);
        Uri destination = new(new Uri(Assert.Single(receiver.Urls)), "/fixture");

        FakeTimeProvider clock = new(new DateTimeOffset(2026, 8, 24, 12, 0, 0, TimeSpan.Zero));
        FakeSecretProtector<WebhookSigningContext> protector = new();
        WebhookEndpoint endpoint = new(new WebhookEndpointId("fixture"), destination, protector.Protect(SigningSecret));
        WebhookJobId jobId = WebhookJobId.Parse(LegacyJobId);
        FakeWebhookTransport capturedQueue = new();
        try {
            // Seed a fixed golden legacy-format job, rather than generating its text using the new serializer.
            await using(ServiceProvider seed = BuildProvider(connectionString, clock, endpoint, protector, capturedQueue, "seed")) {
                await using(AsyncServiceScope scope = seed.CreateAsyncScope()) {
                    await scope.ServiceProvider.GetRequiredService<TestWebhookDbContext>().Database.EnsureCreatedAsync(ct);
                }
                WebhookJobRecord historical = new(jobId, endpoint.Id, LegacyPartition, EventName, LegacyJson,
                    clock.GetUtcNow().AddDays(-1)) { Status = WebhookJobStatus.DeadLettered };
                await seed.GetRequiredService<IWebhookStore>().SaveAsync(historical, ct);
            }

            await using(ServiceProvider replayProvider = BuildProvider(connectionString, clock, endpoint, protector, capturedQueue, "replay")) {
                IWebhookStore store = replayProvider.GetRequiredService<IWebhookStore>();
                Assert.Equal(LegacyJson, (await store.GetJobAsync(jobId, ct))?.SerializedPayload);
                await replayProvider.GetRequiredService<IWebhookDispatcher>().ReplayAsync(jobId, ct);
                WebhookDeliveryJob replay = Assert.Single(capturedQueue.EnqueuedJobs).Job;
                AssertEnvelope(replay, jobId);
                capturedQueue.Clear();
                WebhookDeliveryAttempt result = await replayProvider.GetRequiredService<IWebhookJobHandler>().HandleAsync(replay, ct);
                Assert.IsType<WebhookDeliveryResult.TransientFailure>(result.Result);
                Assert.Equal(WebhookJobStatus.Retrying, (await store.GetJobAsync(jobId, ct))?.Status);
            }

            (WebhookDeliveryJob retryJob, TimeSpan? delay) = Assert.Single(capturedQueue.EnqueuedJobs);
            Assert.Equal(TimeSpan.FromSeconds(1), delay);
            clock.Advance(TimeSpan.FromSeconds(2));
            AssertEnvelope(retryJob, jobId);
            await using(ServiceProvider retryProvider = BuildProvider(connectionString, clock, endpoint, protector, capturedQueue, "retry")) {
                IWebhookJobHandler handler = retryProvider.GetRequiredService<IWebhookJobHandler>();
                Assert.True((await handler.HandleAsync(retryJob, ct)).IsSuccess);
                Assert.IsType<WebhookDeliveryResult.Deduplicated>((await handler.HandleAsync(retryJob, ct)).Result);
                WebhookJobRecord final = Assert.IsType<WebhookJobRecord>(
                    await retryProvider.GetRequiredService<IWebhookStore>().GetJobAsync(jobId, ct));
                Assert.Equal(LegacyJson, final.SerializedPayload);
                Assert.Equal(LegacyPartition, final.PartitionKey);
                Assert.Equal(WebhookJobStatus.Delivered, final.Status);
                Assert.Equal(2, final.Attempts.Count);
            }

            Receipt[] wire = receipts.ToArray();
            Assert.Equal(2, wire.Length);
            Assert.NotEqual(wire[0].Timestamp, wire[1].Timestamp);
            foreach(Receipt receipt in wire) {
                Assert.Equal(Encoding.UTF8.GetBytes(LegacyJson), receipt.Body);
                Assert.Equal("application/json; charset=utf-8", receipt.ContentType);
                Assert.Equal(LegacyJobId, receipt.JobId);
                Assert.Equal($"sha-256=:{Convert.ToBase64String(SHA256.HashData(receipt.Body))}:", receipt.Digest);
                byte[] signedBytes = [.. Encoding.UTF8.GetBytes($"{receipt.JobId}.{receipt.Timestamp}."), .. receipt.Body];
                Assert.Equal($"v1,{Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SigningSecret), signedBytes))}",
                    receipt.Signature);
            }
        }
        finally {
            File.Delete(file);
        }
    }

    private static void AssertEnvelope(WebhookDeliveryJob job, WebhookJobId jobId) {
        Assert.Equal(jobId, job.Id);
        Assert.Equal(LegacyPartition, job.PartitionKey.Value);
        Assert.Equal(new GoldenEvent("İzmir-日本", 42.5m), Assert.IsType<GoldenEvent>(job.Payload));
        Assert.True(job.IsReplay);
    }

    private static ServiceProvider BuildProvider(string connectionString, TimeProvider clock, WebhookEndpoint endpoint,
        FakeSecretProtector<WebhookSigningContext> protector, FakeWebhookTransport transport, string instanceId) {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton(clock);
        services.AddSingleton<ISecretProtector<WebhookSigningContext>>(protector);
        services.AddSingleton<IWebhookTransport>(transport);
        services.Configure<WebhookOptions>(options => options.InstanceId = instanceId);
        services.AddDbContext<TestWebhookDbContext>(options => options.UseSqlite(connectionString));
        services.AddWebhooks().UseEntityFrameworkCoreStore<TestWebhookDbContext>()
            .UseInMemoryEndpoints(endpoint).RegisterEvent<GoldenEvent>(EventName)
            .UseNetworkPolicy(OutboundNetworkPolicy.PublicOnly with {
                AllowedScopes = new HashSet<IPAddressScope> { IPAddressScope.Loopback },
                AllowedPorts = new HashSet<int> { endpoint.TargetUrl.Port }
            })
            .UseContentDigest(ContentDigestAlgorithm.Sha256).UseStandardWebhooksSigning()
            .UseFixedIntervalRetry(3, TimeSpan.FromSeconds(1));
        return services.BuildServiceProvider();
    }

    public sealed record GoldenEvent(string OrderId, decimal Amount) : IWebhookEvent;

    private sealed record Receipt(byte[] Body, string? ContentType, string JobId, string Timestamp, string Signature, string Digest);
}
