using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wiaoj.Serialization.SystemTextJson;
using Wiaoj.Webhooks.Internal;
using Wiaoj.Webhooks.Publishing.Internal;
using Wiaoj.Webhooks.Publishing.Tests.Unit.Fakes;

namespace Wiaoj.Webhooks.Publishing.Tests.Unit.Recovery;

public sealed class StaleBatchPayloadCompatibilityTests {
    [Fact]
    public async Task LegacyStringBatchRehydratesEventAndResumesOnlyRemainingTargetsInOrder() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string legacyJson = """
            { "OrderId": "İzmir-日本", "Amount": 42.500, "LegacyEnvelopeField": true }
            """;
        WebhookBatchId id = WebhookBatchId.Parse("batch_01944ba0d00070008000000000000001");
        WebhookEndpointId first = new("first-already-dispatched");
        WebhookEndpointId second = new("second");
        WebhookEndpointId third = new("third");
        DateTimeOffset now = TimeProvider.System.GetUtcNow();
        InMemoryWebhookBatchStore store = new();
        await store.SaveBatchAsync(new WebhookPublishBatchRecord(id, WebhookNamespace.Default, "order.created",
            legacyJson, [first, second, third], now.AddMinutes(-10)) {
            DispatchedCount = 1,
            LockedBy = "old-publisher",
            LockExpiresAt = now.AddMinutes(-1)
        }, ct);
        FakeWebhookDispatcher dispatcher = new();
        WebhookEventRegistry registry = new(new WebhookEventRegistryOptions((typeof(OrderCreatedWebhookEvent), "order.created")));
        using StaleBatchRecoveryService recovery = new(store, dispatcher, registry,
            new SystemTextJsonSerializer<WebhookSerializerKey>(), Options.Create(new WebhookOptions()), TimeProvider.System,
            NullLogger<StaleBatchRecoveryService>.Instance);

        Assert.Equal(1, await recovery.SweepAndRecoverAsync(ct));
        Assert.Equal([second, third], dispatcher.Calls.Select(x => x.EndpointId).ToArray());
        Assert.Equal([WebhookPartitionKey.From(second), WebhookPartitionKey.From(third)], dispatcher.Calls.Select(x => x.PartitionKey).ToArray());
        Assert.All(dispatcher.Calls, call => Assert.Equal(new OrderCreatedWebhookEvent("İzmir-日本", 42.5m),
            Assert.IsType<OrderCreatedWebhookEvent>(call.Payload)));

        WebhookPublishBatchRecord? completed = await store.GetBatchAsync(id, ct);
        Assert.NotNull(completed);
        Assert.Equal(legacyJson, completed.SerializedPayload);
        Assert.Equal(WebhookBatchStatus.Completed, completed.Status);
        Assert.Equal(3, completed.DispatchedCount);
        Assert.Equal(0, await recovery.SweepAndRecoverAsync(ct));
        Assert.Equal(2, dispatcher.Calls.Count);
    }
}
