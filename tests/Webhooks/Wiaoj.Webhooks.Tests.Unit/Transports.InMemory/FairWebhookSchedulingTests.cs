using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wiaoj.Webhooks.Tests.Unit.TestData;
using Wiaoj.Webhooks.Transports.InMemory;

namespace Wiaoj.Webhooks.Tests.Unit.Transports.InMemory;

public sealed class FairWebhookSchedulingTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherPartitionRunsBeforeFloodDrains_AndFloodExecutesInFifoOrder(bool sharded) {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        InMemoryWebhookTransportOptions options = new() {
            Capacity = 10_002,
            Concurrency = 4,
            FairQueueing = new() { MaxBufferedJobsPerPartition = 10_000 }
        };
        using InMemoryWebhookTransport shard = new(options);
        using ShardedWebhookTransport router = new([shard]);
        IWebhookTransport transport = sharded ? router : shard;
        WebhookEndpointId a = WebhookTestFactory.CreateEndpointId("flood");
        WebhookDeliveryJob[] flood = Enumerable.Range(0, 10_000).Select(_ => WebhookTestFactory.CreateJob(a)).ToArray();
        WebhookDeliveryJob other = WebhookTestFactory.CreateJob(WebhookTestFactory.CreateEndpointId("other"));
        TaskCompletionSource finished = Signal();
        List<WebhookDeliveryJob> starts = [];
        int outstanding = flood.Length + 1;
        CallbackHandler handler = new(job => {
            lock(starts) {
                starts.Add(job);
            }
            if(Interlocked.Decrement(ref outstanding) == 0) {
                finished.TrySetResult();
            }
            return Task.CompletedTask;
        });
        ServiceCollection services = new();
        services.AddSingleton<IWebhookJobHandler>(handler);
        await using ServiceProvider provider = services.BuildServiceProvider();
        using InMemoryWebhookConsumer consumer = new(
            transport, provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options), NullLogger<InMemoryWebhookConsumer>.Instance);

        await transport.EnqueueBatchAsync(flood, cancellation);
        await transport.EnqueueAsync(other, cancellation);
        await consumer.StartAsync(cancellation);
        try {
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
            Assert.Equal(flood, starts.Where(job => job != other));
            Assert.InRange(starts.IndexOf(other), 0, flood.Length - 1);
        }
        finally {
            await consumer.StopAsync(cancellation);
        }
    }

    [Fact]
    public async Task SaturatedPartitionDoesNotBlockOtherProducers_AndItsUnadmittedWriteCanCancel() {
        using InMemoryWebhookTransport transport = new(new InMemoryWebhookTransportOptions {
            Capacity = 4, FairQueueing = new() { MaxBufferedJobsPerPartition = 2 }
        });
        WebhookEndpointId a = WebhookTestFactory.CreateEndpointId("flood");
        WebhookDeliveryJob first = WebhookTestFactory.CreateJob(a);
        WebhookDeliveryJob second = WebhookTestFactory.CreateJob(a);
        WebhookDeliveryJob other = WebhookTestFactory.CreateJob(WebhookTestFactory.CreateEndpointId("other"));
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using CancellationTokenSource admission = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        await transport.EnqueueAsync(first, cancellation);
        await transport.EnqueueAsync(second, cancellation);
        Task blocked = transport.EnqueueAsync(WebhookTestFactory.CreateJob(a), admission.Token);
        Assert.False(blocked.IsCompleted);
        await transport.EnqueueAsync(other, cancellation).WaitAsync(TimeSpan.FromSeconds(2), cancellation);
        await admission.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked);
        Assert.Same(first, await transport.Reader.ReadAsync(cancellation));
        Assert.Same(other, await transport.Reader.ReadAsync(cancellation));
        Assert.False(transport.Reader.TryRead(out _));
        transport.CompleteExecution(first.PartitionKey);
        Assert.Same(second, await transport.Reader.ReadAsync(cancellation));
        transport.CompleteExecution(second.PartitionKey);
        transport.CompleteExecution(other.PartitionKey);
        Assert.False(transport.Reader.TryRead(out _));
    }

    [Fact]
    public async Task AReadyDelayedJobCanPassAnotherPartitionsFullQueue() {
        using InMemoryWebhookTransport transport = new(new InMemoryWebhookTransportOptions {
            Capacity = 4, FairQueueing = new() { MaxBufferedJobsPerPartition = 1 }
        });
        WebhookEndpointId a = WebhookTestFactory.CreateEndpointId("flood");
        WebhookDeliveryJob first = WebhookTestFactory.CreateJob(a);
        WebhookDeliveryJob held = WebhookTestFactory.CreateJob(a);
        WebhookDeliveryJob other = WebhookTestFactory.CreateJob(WebhookTestFactory.CreateEndpointId("other"));
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        await transport.EnqueueAsync(first, cancellation);

        // Reserve the slot without finishing the head. Fill the newly available buffer so the held delay still cannot enter.
        Assert.Same(first, await transport.Reader.ReadAsync(cancellation));
        WebhookDeliveryJob fill = WebhookTestFactory.CreateJob(a);
        Task fillAttempt = transport.EnqueueAsync(fill, cancellation);
        await fillAttempt.WaitAsync(TimeSpan.FromSeconds(2), cancellation);
        await transport.EnqueueAsync(held, TimeSpan.FromMilliseconds(1), cancellation);
        await transport.EnqueueAsync(other, TimeSpan.FromMilliseconds(5), cancellation);
        WebhookDeliveryJob visible = await transport.Reader.ReadAsync(cancellation).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(2), cancellation);

        Assert.Same(other, visible);
        transport.CompleteExecution(visible.PartitionKey);
        transport.CompleteExecution(first.PartitionKey);
        transport.CompleteExecution((await transport.Reader.ReadAsync(cancellation)).PartitionKey);
        transport.CompleteExecution((await transport.Reader.ReadAsync(cancellation).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(2), cancellation)).PartitionKey);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class CallbackHandler(Func<WebhookDeliveryJob, Task> handle) : IWebhookJobHandler {
        public async Task<WebhookDeliveryAttempt> HandleAsync(WebhookDeliveryJob job, CancellationToken cancellationToken = default) {
            await handle(job);
            return null!;
        }
    }
}
