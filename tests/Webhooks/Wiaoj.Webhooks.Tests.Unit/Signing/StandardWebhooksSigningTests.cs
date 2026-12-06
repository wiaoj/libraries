using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using System.Text;
using Wiaoj.Security;
using Wiaoj.Security.Testing;
using Wiaoj.Webhooks.Signing;
using Wiaoj.Webhooks.Tests.Unit.TestData;

namespace Wiaoj.Webhooks.Tests.Unit.Signing;

[Trait("Category", "Unit")]
[Trait("Feature", "Signing")]
[Trait("Component", "StandardWebhooks")]
public sealed class StandardWebhooksSigningTests {
    // The specification's own reference vector (standard-webhooks/standard-webhooks, the libraries' shared test).
    private const string SpecSecret = "whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw";
    private const string SpecId = "msg_p5jXN8AQM9LWM0D4loKWxJek";
    private const long SpecTimestamp = 1614265330;
    private const string SpecBody = """{"test": 2432232314}""";
    private const string SpecSignature = "v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=";

    // Outbound policy requires a generated UUIDv7 job ID. Keep the upstream vector above unchanged.
    private const string JobId = "job_01944ba0d00070008000000000000001";
    private const string JobSignature = "v1,Bxj2+o2fJ0dXMxb3jIJxOYjIN2YYscnnxwB306NyED0=";
    private const string SecondaryJobSignature = "v1,rFfaFNN3QwOZxhK0pIqEigK950tFqHgkBxMWiX9itko=";

    private static byte[] SpecKey => StandardWebhooksSignature.KeyOf(Encoding.UTF8.GetBytes(SpecSecret));

    [Fact]
    public void Sign_MatchesTheSpecificationsReferenceVector() {
        Assert.Equal(SpecSignature, StandardWebhooksSignature.Sign(SpecId, SpecTimestamp, Encoding.UTF8.GetBytes(SpecBody), SpecKey));
    }

    [Fact]
    public void Verify_AcceptsTheReferenceVector_AmongOtherVersions_AndRefusesAnythingChanged() {
        DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(SpecTimestamp);
        byte[] body = Encoding.UTF8.GetBytes(SpecBody);
        TimeSpan tolerance = TimeSpan.FromMinutes(5);

        Assert.True(StandardWebhooksSignature.Verify(SpecId, SpecTimestamp, body, $"v1a,abc {SpecSignature}", SpecKey, tolerance, now));
        Assert.False(StandardWebhooksSignature.Verify("msg_other", SpecTimestamp, body, SpecSignature, SpecKey, tolerance, now));
        Assert.False(StandardWebhooksSignature.Verify(SpecId, SpecTimestamp + 1, body, SpecSignature, SpecKey, tolerance, now));
        Assert.False(StandardWebhooksSignature.Verify(SpecId, SpecTimestamp, Encoding.UTF8.GetBytes("""{"test": 1}"""), SpecSignature, SpecKey, tolerance, now));
        Assert.False(StandardWebhooksSignature.Verify(SpecId, SpecTimestamp, body, SpecSignature, SpecKey, tolerance, now.AddMinutes(6)));
    }

    [Fact]
    public void FormatSecret_RoundTripsThroughKeyOf_AndASecretWithoutThePrefixIsItsOwnKey() {
        byte[] key = [1, 2, 3, 4, 5, 6, 7, 8];
        string secret = StandardWebhooksSignature.FormatSecret(key);

        Assert.StartsWith(StandardWebhooksSignature.SecretPrefix, secret);
        Assert.Equal(key, StandardWebhooksSignature.KeyOf(Encoding.UTF8.GetBytes(secret)));
        Assert.Equal("raw-key"u8.ToArray(), StandardWebhooksSignature.KeyOf("raw-key"u8));
        Assert.Throws<FormatException>(() => StandardWebhooksSignature.KeyOf("whsec_***"u8));
    }

    [Fact]
    public async Task TheMiddleware_SetsTheThreeHeaders_SignedUnderTheJobsId() {
        FakeSecretProtector<WebhookSigningContext> protector = new();
        FakeTimeProvider time = new(DateTimeOffset.FromUnixTimeSeconds(SpecTimestamp));
        StandardWebhooksSigningMiddleware middleware = new(protector, time);
        WebhookDeliveryContext context = WebhookTestFactory.CreateContext(
            jobId: WebhookJobId.Parse(JobId),
            endpoint: WebhookTestFactory.CreateEndpoint(protector.Protect(SpecSecret)),
            serializedPayload: SpecBody);

        bool called = false;
        await middleware.InvokeAsync(context, (_, _) => { called = true; return Task.CompletedTask; }, TestContext.Current.CancellationToken);

        Assert.True(called);
        IReadOnlyDictionary<string, string> headers = context.GetHeaders();
        Assert.Equal(JobId, headers[StandardWebhooksSignature.IdHeader]);
        Assert.Equal(SpecTimestamp.ToString(System.Globalization.CultureInfo.InvariantCulture), headers[StandardWebhooksSignature.TimestampHeader]);
        Assert.Equal(JobSignature, headers[StandardWebhooksSignature.SignatureHeader]);
    }

    [Fact]
    public async Task AMessageIdOfTheApplications_IsSentAndSignedInsteadOfTheJobsId_AndSurvivesAClone() {
        const string messageId = "whd_4fZ2kq9Lr7";
        FakeSecretProtector<WebhookSigningContext> protector = new();
        FakeTimeProvider time = new(DateTimeOffset.FromUnixTimeSeconds(SpecTimestamp));
        StandardWebhooksSigningMiddleware middleware = new(protector, time);
        WebhookDeliveryContext context = WebhookTestFactory.CreateContext(
            jobId: WebhookJobId.Parse(JobId),
            endpoint: WebhookTestFactory.CreateEndpoint(protector.Protect(SpecSecret)),
            serializedPayload: SpecBody);
        context = new WebhookDeliveryContext {
            JobId = context.JobId,
            MessageId = messageId,
            Endpoint = context.Endpoint,
            PartitionKey = context.PartitionKey,
            EventType = context.EventType,
            Event = context.Event,
            SerializedPayload = context.SerializedPayload,
            AttemptHistory = context.AttemptHistory,
        }.DeepClone();

        await middleware.InvokeAsync(context, static (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);

        IReadOnlyDictionary<string, string> headers = context.GetHeaders();
        Assert.Equal(messageId, headers[StandardWebhooksSignature.IdHeader]);
        Assert.True(StandardWebhooksSignature.Verify(messageId, SpecTimestamp, Encoding.UTF8.GetBytes(SpecBody),
            headers[StandardWebhooksSignature.SignatureHeader], StandardWebhooksSignature.KeyOf(Encoding.UTF8.GetBytes(SpecSecret)),
            TimeSpan.FromMinutes(5), time.GetUtcNow()));
        Assert.False(StandardWebhooksSignature.Verify(JobId, SpecTimestamp, Encoding.UTF8.GetBytes(SpecBody),
            headers[StandardWebhooksSignature.SignatureHeader], StandardWebhooksSignature.KeyOf(Encoding.UTF8.GetBytes(SpecSecret)),
            TimeSpan.FromMinutes(5), time.GetUtcNow()));
    }

    [Fact]
    public async Task TheMiddleware_SignsUnderBothSecretsWhileOneIsRotated() {
        FakeSecretProtector<WebhookSigningContext> protector = new();
        FakeTimeProvider time = new(DateTimeOffset.FromUnixTimeSeconds(SpecTimestamp));
        StandardWebhooksSigningMiddleware middleware = new(protector, time);
        string next = StandardWebhooksSignature.FormatSecret([9, 8, 7, 6, 5, 4, 3, 2]);
        WebhookEndpoint endpoint = WebhookTestFactory.CreateEndpoint(protector.Protect(SpecSecret)) with {
            SecondarySecret = protector.Protect(next),
        };
        WebhookDeliveryContext context = WebhookTestFactory.CreateContext(jobId: WebhookJobId.Parse(JobId), endpoint: endpoint, serializedPayload: SpecBody);

        await middleware.InvokeAsync(context, static (_, _) => Task.CompletedTask, TestContext.Current.CancellationToken);

        string header = context.GetHeaders()[StandardWebhooksSignature.SignatureHeader];
        byte[] body = Encoding.UTF8.GetBytes(SpecBody);
        DateTimeOffset now = time.GetUtcNow();
        Assert.Equal(JobSignature + " " + SecondaryJobSignature, header);
        Assert.True(StandardWebhooksSignature.Verify(JobId, SpecTimestamp, body, header,
            StandardWebhooksSignature.KeyOf(Encoding.UTF8.GetBytes(next)), TimeSpan.FromMinutes(5), now));
    }

    [Fact]
    public void TheDeliveryPipeline_IsRegisteredByTheEngine_WithNothingAroundIt() {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddWiaojWebhooks();

        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetRequiredService<IWebhookDeliveryPipeline>());
        Assert.Empty(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>());
    }
}
