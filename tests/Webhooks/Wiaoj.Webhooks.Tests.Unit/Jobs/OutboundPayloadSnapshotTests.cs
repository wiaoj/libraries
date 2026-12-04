using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Wiaoj.Security.Testing;
using Wiaoj.Serialization.SystemTextJson;
using Wiaoj.Webhooks.Internal;
using Wiaoj.Webhooks.Security;
using Wiaoj.Webhooks.Signing;
using Wiaoj.Webhooks.Tests.Unit.Fakes;
using Wiaoj.Webhooks.Tests.Unit.TestData;

namespace Wiaoj.Webhooks.Tests.Unit.Jobs;

public sealed class OutboundPayloadSnapshotTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dispatch_Retry_And_Replay_SendTheStoredJsonWithoutWorkerSerialization(bool useBatchDispatch) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string secret = "test-outbound-signing-key";
        FakeTimeProvider clock = new();
        InMemoryWebhookStore store = new(clock);
        FakeWebhookTransport transport = new();
        FakeSecretProtector<WebhookSigningContext> protector = new();
        WebhookEndpoint endpoint = WebhookTestFactory.CreateEndpoint(protector.Protect(secret));
        FakeWebhookEndpointResolver resolver = new FakeWebhookEndpointResolver().Register(endpoint);
        using CapturingReceiver receiver = new();
        WebhookPipelineRunner pipeline = new([
            new ContentDigestMiddleware(new() { Algorithm = ContentDigestAlgorithm.Sha256 }),
            new StandardWebhooksSigningMiddleware(protector, clock)
        ], WebhookTestFactory.CreateDeliverer(receiver, timeProvider: clock), clock, NullLogger<WebhookPipelineRunner>.Instance);

        SystemTextJsonSerializer<WebhookSerializerKey> dispatcherSerializer = new(new JsonSerializerOptions {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });
        FakeWebhookSerializer workerSerializer = new("""{"unexpected":"worker reserialized the event"}""");
        WebhookDispatcher dispatcher = WebhookTestFactory.CreateDispatcher(
            store: store, transport: transport, endpointResolver: resolver, serializer: dispatcherSerializer, timeProvider: clock);
        WebhookJobHandler worker = new(store, resolver, workerSerializer, pipeline, clock, NullLogger<WebhookJobHandler>.Instance);

        OrderCreatedWebhookEvent payload = WebhookTestFactory.CreateEvent("İzmir-日本");
        WebhookDeliveryHandle handle = useBatchDispatch
            ? Assert.Single(await dispatcher.DispatchBatchAsync(endpoint.Id, new[] { payload }, null, ct))
            : await dispatcher.DispatchAsync(endpoint.Id, payload, WebhookPartitionKey.From(endpoint.Id), ct);
        WebhookJobRecord? record = await store.GetJobAsync(handle.JobId, ct);
        Assert.NotNull(record);
        string storedJson = record.SerializedPayload;
        Assert.Contains("İzmir-日本", storedJson);
        Assert.Contains("\"orderId\"", storedJson);
        byte[] expectedBody = Encoding.UTF8.GetBytes(storedJson);

        WebhookDeliveryJob job = Assert.Single(transport.EnqueuedJobs).Job;
        Assert.IsType<WebhookDeliveryResult.TransientFailure>((await worker.HandleAsync(job, ct)).Result);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await worker.HandleAsync(job, ct)).IsSuccess);
        clock.Advance(TimeSpan.FromMinutes(1));
        await dispatcher.ReplayAsync(handle.JobId, ct);
        Assert.Equal(2, transport.EnqueuedJobs.Count);
        WebhookDeliveryJob replay = transport.EnqueuedJobs[1].Job;
        Assert.True(replay.IsReplay);
        Assert.Equal(payload, Assert.IsType<OrderCreatedWebhookEvent>(replay.Payload));
        Assert.True((await worker.HandleAsync(replay, ct)).IsSuccess);

        Assert.Null(workerSerializer.LastSerializedCall);
        Assert.Equal(3, receiver.Received.Count);
        Assert.Equal(3, receiver.Received.Select(receipt => receipt.Timestamp).Distinct().Count());
        foreach(Receipt receipt in receiver.Received) {
            Assert.Equal(expectedBody, receipt.Body);
            Assert.Equal("application/json; charset=utf-8", receipt.ContentType);
            Assert.Equal(handle.JobId.ToString(), receipt.Id);
            Assert.Equal($"sha-256=:{Convert.ToBase64String(SHA256.HashData(receipt.Body))}:", receipt.Digest);

            byte[] signedBytes = [.. Encoding.UTF8.GetBytes($"{receipt.Id}.{receipt.Timestamp}."), .. receipt.Body];
            byte[] mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signedBytes);
            Assert.Equal($"v1,{Convert.ToBase64String(mac)}", receipt.Signature);
        }
    }

    private sealed record Receipt(byte[] Body, string? ContentType, string Id, string Timestamp, string Digest, string Signature);

    private sealed class CapturingReceiver : HttpMessageHandler {
        public List<Receipt> Received { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            HttpContent content = Assert.IsAssignableFrom<HttpContent>(request.Content);
            this.Received.Add(new(
                await content.ReadAsByteArrayAsync(cancellationToken),
                content.Headers.ContentType?.ToString(),
                request.Headers.GetValues("webhook-id").Single(),
                request.Headers.GetValues("webhook-timestamp").Single(),
                request.Headers.GetValues("Content-Digest").Single(),
                request.Headers.GetValues("webhook-signature").Single()));

            return new HttpResponseMessage(this.Received.Count == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
        }
    }
}
