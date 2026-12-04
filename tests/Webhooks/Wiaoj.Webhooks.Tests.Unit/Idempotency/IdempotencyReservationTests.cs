using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Webhooks.Idempotency;
using Wiaoj.Webhooks.Internal;
using Wiaoj.Webhooks.Tests.Unit.Fakes;
using Wiaoj.Webhooks.Tests.Unit.TestData;

namespace Wiaoj.Webhooks.Tests.Unit.Idempotency;

public sealed class IdempotencyReservationTests {
    [Fact]
    public async Task Expired_owner_cannot_delete_or_complete_the_replacement() {
        FakeTimeProvider clock = new();
        InMemoryIdempotencyStore store = new(clock);
        IdempotencyKey key = new("owner-check");
        Guid first = Guid.NewGuid();
        Guid next = Guid.NewGuid();
        TimeSpan ttl = TimeSpan.FromSeconds(1);
        CancellationToken ct = TestContext.Current.CancellationToken;

        Assert.Equal(IdempotencyReservationStatus.Acquired, await store.TryReserveAsync(key, first, ttl, ct));
        clock.Advance(ttl);
        Assert.Equal(IdempotencyReservationStatus.Acquired, await store.TryReserveAsync(key, next, ttl, ct));
        Assert.False(await store.TryReleaseAsync(key, first, ct));
        Assert.False(await store.TryCompleteAsync(key, first, ct));
        Assert.Equal(IdempotencyReservationStatus.Pending, await store.TryReserveAsync(key, first, ttl, ct));
        Assert.True(await store.TryCompleteAsync(key, next, ct));
        Assert.False(await store.TryReleaseAsync(key, next, ct));
        Assert.Equal(IdempotencyReservationStatus.Processed, await store.TryReserveAsync(key, first, ttl, ct));
        clock.Advance(ttl);
        Assert.False(await store.ContainsAsync(key, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failure_before_deliverer_releases_even_if_caller_cancelled(bool cancel) {
        InMemoryIdempotencyStore store = new();
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        WebhookDeliveryContext context = WebhookTestFactory.CreateContext();
        DefaultIdempotencyKeyGenerator keys = new();
        FakeWebhookDeliverer deliverer = new();
        WebhookPipelineRunner runner = new([
            Middleware(store, keys),
            new BeforeSend((_, _) => {
                if(cancel) {
                    caller.Cancel();
                    caller.Token.ThrowIfCancellationRequested();
                }
                return Task.FromException(new InvalidOperationException("pre-send failure"));
            })
        ], deliverer, TimeProvider.System, NullLogger<WebhookPipelineRunner>.Instance);

        if(cancel) {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(context, caller.Token));
        }
        else {
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(context, caller.Token));
        }

        Assert.Empty(deliverer.ReceivedContexts);
        Assert.False(await store.ContainsAsync(keys.GenerateKey(context), ct));
    }

    [Fact]
    public async Task Post_dispatch_timeout_is_not_retried_or_reported_as_a_successful_duplicate() {
        InMemoryIdempotencyStore store = new();
        DefaultIdempotencyKeyGenerator keys = new();
        FakeWebhookDeliverer deliverer = new(WebhookDeliveryResult.Timeout("no response"));
        WebhookDeliveryContext first = WebhookTestFactory.CreateContext();
        WebhookPipelineRunner runner = new([Middleware(store, keys)], deliverer, TimeProvider.System, NullLogger<WebhookPipelineRunner>.Instance);
        CancellationToken ct = TestContext.Current.CancellationToken;

        WebhookDeliveryAttempt attempt = await runner.RunAsync(first, ct);
        Assert.Equal(PermanentFailureReason.DeliveryOutcomeUnknown, Assert.IsType<WebhookDeliveryResult.PermanentFailure>(attempt.Result).Reason);
        WebhookDeliveryContext retry = WebhookTestFactory.CreateContext(first.Endpoint);
        attempt = await runner.RunAsync(retry, ct);
        Assert.Equal(PermanentFailureReason.DeliveryOutcomeUnknown, Assert.IsType<WebhookDeliveryResult.PermanentFailure>(attempt.Result).Reason);
        Assert.Single(deliverer.ReceivedContexts);
        Assert.True(await store.ContainsAsync(keys.GenerateKey(first), ct));
    }

    [Fact]
    public async Task Cancellation_inside_deliverer_keeps_the_reservation_unconfirmed() {
        InMemoryIdempotencyStore store = new();
        DefaultIdempotencyKeyGenerator keys = new();
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        WebhookDeliveryContext first = WebhookTestFactory.CreateContext();
        WebhookPipelineRunner runner = new([Middleware(store, keys)], new CancelDuringDelivery(caller), TimeProvider.System, NullLogger<WebhookPipelineRunner>.Instance);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(first, caller.Token));
        Assert.True(await store.ContainsAsync(keys.GenerateKey(first), ct));
        WebhookDeliveryAttempt second = await runner.RunAsync(WebhookTestFactory.CreateContext(first.Endpoint), ct);
        Assert.Equal(PermanentFailureReason.DeliveryOutcomeUnknown, Assert.IsType<WebhookDeliveryResult.PermanentFailure>(second.Result).Reason);
    }

    private sealed class CancelDuringDelivery(CancellationTokenSource caller) : IWebhookDeliverer {
        public Task<WebhookDeliveryResult> DeliverAsync(WebhookDeliveryContext context, CancellationToken cancellationToken = default) {
            caller.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Unexpected second call to the deliverer.");
        }
    }

    private static IdempotencyMiddleware Middleware(InMemoryIdempotencyStore store, DefaultIdempotencyKeyGenerator keys) =>
        new(store, keys, new IdempotencyOptions(), NullLogger<IdempotencyMiddleware>.Instance);

    private sealed class BeforeSend(WebhookDelegate action) : IWebhookMiddleware {
        public Task InvokeAsync(WebhookDeliveryContext context, WebhookDelegate next, CancellationToken cancellationToken = default) =>
            action(context, cancellationToken);
    }
}
