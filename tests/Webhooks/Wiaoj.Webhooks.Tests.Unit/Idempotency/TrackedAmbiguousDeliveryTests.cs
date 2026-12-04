using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.Serialization.SystemTextJson;
using Wiaoj.Webhooks.Idempotency;
using Wiaoj.Webhooks.Internal;
using Wiaoj.Webhooks.Tests.Unit.Fakes;
using Wiaoj.Webhooks.Tests.Unit.TestData;

namespace Wiaoj.Webhooks.Tests.Unit.Idempotency;

public sealed class TrackedAmbiguousDeliveryTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Persisted_dispatch_failure_fences_recovery_even_if_status_write_was_interrupted(bool cancel) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        FakeTimeProvider clock = new();
        InMemoryWebhookStore store = new(clock);
        InMemoryIdempotencyStore claims = new(clock);
        FakeWebhookTransport transport = new();
        SystemTextJsonSerializer<WebhookSerializerKey> serializer = new();
        FakeWebhookEndpointResolver resolver = new();
        WebhookEndpoint endpoint = WebhookTestFactory.CreateEndpoint();
        resolver.Register(endpoint);
        GatedFailure deliverer = new(cancel);
        IdempotencyMiddleware middleware = new(claims, new DefaultIdempotencyKeyGenerator(),
            new IdempotencyOptions { Window = TimeSpan.FromSeconds(1) }, NullLogger<IdempotencyMiddleware>.Instance);
        WebhookPipelineRunner pipeline = new([middleware], deliverer, clock, NullLogger<WebhookPipelineRunner>.Instance);
        WebhookJobHandler worker = new(store, resolver, serializer, pipeline, clock, NullLogger<WebhookJobHandler>.Instance);
        WebhookDispatcher dispatcher = WebhookTestFactory.CreateDispatcher(store: store, transport: transport,
            serializer: serializer, endpointResolver: resolver);

        WebhookDeliveryHandle handle = await dispatcher.DispatchAsync(endpoint.Id, WebhookTestFactory.CreateEvent(), ct);
        WebhookDeliveryJob job = Assert.Single(transport.EnqueuedJobs).Job;
        Task<WebhookDeliveryAttempt> work = worker.HandleAsync(job, caller.Token);
        await deliverer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        if(cancel) {
            caller.Cancel();
        }
        deliverer.Resume.SetResult();

        if(cancel) {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        } else {
            await work;
        }

        WebhookJobRecord? stored = await store.GetJobAsync(handle.JobId, ct);
        Assert.NotNull(stored);
        Assert.Equal(WebhookJobStatus.DeadLettered, stored.Status);
        WebhookDeliveryAttempt persisted = Assert.Single(stored.Attempts);
        Assert.Equal(PermanentFailureReason.DeliveryOutcomeUnknown, Assert.IsType<WebhookDeliveryResult.PermanentFailure>(persisted.Result).Reason);

        // Reconstruct the durable snapshot after an interrupted status write: the audit
        // row exists, but the same job is still marked InFlight with its original lease.
        stored.Status = WebhookJobStatus.InFlight;
        stored.LockExpiresAt = clock.GetUtcNow();
        await store.SaveAsync(stored, ct);
        clock.Advance(TimeSpan.FromMinutes(10));
        StaleJobRecoveryService recovery = WebhookTestFactory.CreateRecoveryService(store, transport, timeProvider: clock);

        Assert.Equal(0, await recovery.SweepAndRecoverAsync(ct));
        Assert.Single(transport.EnqueuedJobs);
        Assert.Equal(1, deliverer.Calls);
        Assert.Equal(WebhookJobStatus.DeadLettered, (await store.GetJobAsync(handle.JobId, ct))!.Status);
    }

    private sealed class GatedFailure(bool cancel) : IWebhookDeliverer {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls { get; private set; }

        public async Task<WebhookDeliveryResult> DeliverAsync(WebhookDeliveryContext context, CancellationToken cancellationToken = default) {
            this.Calls++;
            this.Entered.SetResult();
            await this.Resume.Task;
            if(cancel) {
                cancellationToken.ThrowIfCancellationRequested();
            }
            throw new IOException("Receiver response body could not be read.");
        }
    }
}
