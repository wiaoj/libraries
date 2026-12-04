using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Serialization;
using Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration.Infrastructure;
using Wiaoj.Webhooks.Publishing;

namespace Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration.EfCore;

public sealed class BatchTargetPersistenceTests : StoreTestBase {
    protected override StoreBackend CreateBackend() => new SqliteStoreBackend();

    [Fact]
    public async Task TargetColumnIsCompatibleWithPreviousJsonAndIndependentOfPayloadSettings() {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string[] targets = ["b-é", "A<quote>\"", "b-é"];
        string formerJson = JsonSerializer.Serialize(targets);
        Assert.NotEqual(formerJson, this.Services.GetRequiredService<ISerializer<WebhookSerializerKey>>().SerializeToString(targets));
        WebhookPublishBatchRecord batch = new(
            WebhookBatchId.New(), new WebhookNamespace("tenant-a"), "order.created", """{"orderId":7}""",
            [.. targets.Select(static id => new WebhookEndpointId(id))], this.Time.GetUtcNow());
        await this.BatchStore.SaveBatchAsync(batch, cancellationToken);

        await using AsyncServiceScope scope = this.Services.CreateAsyncScope();
        TestWebhookDbContext context = scope.ServiceProvider.GetRequiredService<TestWebhookDbContext>();
        WebhookPublishBatchEntity row = await context.Set<WebhookPublishBatchEntity>()
            .SingleAsync(cancellationToken);
        Assert.Equal(formerJson, row.TargetEndpoints);
        Assert.Equal(targets, JsonSerializer.Deserialize<string[]>(row.TargetEndpoints));

        row.TargetEndpoints = $"  {formerJson}  ";
        await context.SaveChangesAsync(cancellationToken);
        WebhookPublishBatchRecord? historical = await this.BatchStore.GetBatchAsync(batch.Id, cancellationToken);
        Assert.NotNull(historical);
        Assert.Equal(targets, historical.TargetEndpoints.Select(static id => id.Value));
        Assert.Equal(batch.SerializedPayload, historical.SerializedPayload);

        row.TargetEndpoints = "null";
        await context.SaveChangesAsync(cancellationToken);
        WebhookPublishBatchRecord? nullTargets = await this.BatchStore.GetBatchAsync(batch.Id, cancellationToken);
        Assert.NotNull(nullTargets);
        Assert.Empty(nullTargets.TargetEndpoints);

        foreach(string malformed in new[] { "{}", "   " }) {
            row.TargetEndpoints = malformed;
            await context.SaveChangesAsync(cancellationToken);
            await Assert.ThrowsAsync<JsonException>(async () =>
                await this.BatchStore.GetBatchAsync(batch.Id, cancellationToken));
        }
    }

    protected override void ConfigureServices(IServiceCollection services) {
        services.AddWebhooks().ConfigureJsonSerializer(static options => {
            options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        });
    }
}
