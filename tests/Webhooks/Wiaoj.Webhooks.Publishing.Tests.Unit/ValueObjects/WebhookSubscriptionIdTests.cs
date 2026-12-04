using System.Text.Json;
using Wiaoj.Identifiers;

namespace Wiaoj.Webhooks.Publishing.Tests.Unit.ValueObjects;

public sealed class WebhookSubscriptionIdTests {
    [Fact]
    public void PublishingIdsKeepTheirOwnCanonicalTextUnderAes() {
        using IDisposable scope = IdCodec.Override(new AesIdCodec(new byte[32]));

        const string batchText = "batch_01944ba0d00070008000000000000001";
        const string subscriptionText = "sub_01944ba0d00070008000000000000001";
        WebhookBatchId batch = WebhookBatchId.Parse(batchText);
        WebhookSubscriptionId subscription = WebhookSubscriptionId.Parse(subscriptionText);

        Assert.Equal(batchText, batch.ToString());
        Assert.Equal(subscriptionText, subscription.ToString());
        Assert.False(WebhookBatchId.TryParse(subscriptionText, out _));
        Assert.False(WebhookSubscriptionId.TryParse(batchText, out _));
        Assert.Equal(batch, JsonSerializer.Deserialize<WebhookBatchId>(JsonSerializer.Serialize(batch)));
        Assert.Equal(subscription, JsonSerializer.Deserialize<WebhookSubscriptionId>(JsonSerializer.Serialize(subscription)));
        Assert.Equal(7, WebhookBatchId.New().ToGuid().Version);
        Assert.Equal(7, WebhookSubscriptionId.New().ToGuid().Version);
    }
}
