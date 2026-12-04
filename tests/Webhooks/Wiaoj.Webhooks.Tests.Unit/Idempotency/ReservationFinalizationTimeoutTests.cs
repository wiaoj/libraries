using Microsoft.Extensions.Logging.Abstractions;
using Wiaoj.Webhooks.Idempotency;
using Wiaoj.Webhooks.Tests.Unit.TestData;

namespace Wiaoj.Webhooks.Tests.Unit.Idempotency;

public sealed class ReservationFinalizationTimeoutTests {
    [Fact]
    public async Task Slow_custom_completion_cannot_hold_delivery_open() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        NeverCompletingStore store = new();
        IdempotencyMiddleware middleware = new(store, new DefaultIdempotencyKeyGenerator(), new IdempotencyOptions(),
            NullLogger<IdempotencyMiddleware>.Instance);
        WebhookDeliveryContext context = WebhookTestFactory.CreateContext();
        await middleware.InvokeAsync(context, (delivery, _) => {
            delivery.SetResult(WebhookDeliveryResult.Success(200, "ok"));
            return Task.CompletedTask;
        }, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.True(context.HasSuccessResult());
        Assert.True(store.ObservedToken.IsCancellationRequested);
        Assert.False(store.Pending.Task.IsCompleted);
        store.Pending.SetResult(false);
    }

    private sealed class NeverCompletingStore : IOwnedIdempotencyStore {
        public readonly TaskCompletionSource<bool> Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken ObservedToken { get; private set; }

        public ValueTask<IdempotencyReservationStatus> TryReserveAsync(IdempotencyKey key, Guid owner, TimeSpan window, CancellationToken cancellationToken) =>
            ValueTask.FromResult(IdempotencyReservationStatus.Acquired);

        public ValueTask<bool> TryCompleteAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken) {
            this.ObservedToken = cancellationToken;
            return new(this.Pending.Task);
        }
        public ValueTask<bool> TryReleaseAsync(IdempotencyKey key, Guid owner, CancellationToken cancellationToken) => throw new NotSupportedException();
        public ValueTask<bool> ContainsAsync(IdempotencyKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask MarkProcessedAsync(IdempotencyKey key, TimeSpan window, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryMarkProcessedAsync(IdempotencyKey key, TimeSpan window, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask RemoveAsync(IdempotencyKey key, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
