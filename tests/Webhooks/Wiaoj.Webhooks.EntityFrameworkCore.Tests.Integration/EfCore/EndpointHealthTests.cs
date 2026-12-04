using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Security.Testing;

namespace Wiaoj.Webhooks.EntityFrameworkCore.Tests.Integration.EfCore;

public sealed class EndpointHealthTests {
    [Fact]
    public async Task QuarantinePersistsAcrossProvidersAndRecoveryRequiresSuccessfulPing() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);
        FakeSecretProtector<WebhookSigningContext> protector = new();
        WebhookEndpointId target = new("failing");
        WebhookEndpointId healthy = new("unaffected");
        WebhookEndpoint[] endpoints = [
            new(target, new Uri("https://failing.example.test/events"), protector.Protect("health-fixture-secret")),
            new(healthy, new Uri("https://healthy.example.test/events"), protector.Protect("health-fixture-secret"))
        ];
        FixtureTransport transport = new();
        FixtureDeliverer deliverer = new();
        WebhookDeliveryHandle first = default!;
        WebhookDeliveryHandle queued = default!;
        await using(ServiceProvider before = BuildProvider(connection, endpoints, transport, deliverer)) {
            await using(AsyncServiceScope scope = before.CreateAsyncScope()) {
                await scope.ServiceProvider.GetRequiredService<HealthDbContext>().Database.EnsureCreatedAsync(ct);
            }
            IWebhookDispatcher dispatcher = before.GetRequiredService<IWebhookDispatcher>();
            IWebhookJobHandler worker = before.GetRequiredService<IWebhookJobHandler>();
            first = await dispatcher.DispatchAsync(target, new HealthTestEvent(1), WebhookPartitionKey.From(target), ct);
            _ = await dispatcher.DispatchAsync(target, new HealthTestEvent(2), WebhookPartitionKey.From(target), ct);
            queued = await dispatcher.DispatchAsync(target, new HealthTestEvent(3), WebhookPartitionKey.From(target), ct);
            await worker.HandleAsync(transport.Jobs.Dequeue(), ct);
            await worker.HandleAsync(transport.Jobs.Dequeue(), ct);
            Assert.Equal(2, deliverer.SendCount);
        }

        await using ServiceProvider after = BuildProvider(connection, endpoints, transport, deliverer);
        IWebhookDispatcher reopened = after.GetRequiredService<IWebhookDispatcher>();
        IWebhookJobHandler nextWorker = after.GetRequiredService<IWebhookJobHandler>();
        IWebhookStore store = after.GetRequiredService<IWebhookStore>();
        await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(
            () => reopened.DispatchAsync(target, new HealthTestEvent(4), WebhookPartitionKey.From(target), ct));
        await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(
            () => reopened.DispatchBatchAsync(target, new[] { new HealthTestEvent(5) }, null, ct));
        await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(() => reopened.ReplayAsync(first.JobId, ct));
        await nextWorker.HandleAsync(Assert.Single(transport.Jobs), ct);
        transport.Jobs.Clear();
        Assert.Equal(2, deliverer.SendCount);
        WebhookJobRecord queuedRecord = Assert.IsType<WebhookJobRecord>(await store.GetJobAsync(queued.JobId, ct));
        Assert.Equal(WebhookJobStatus.DeadLettered, queuedRecord.Status);
        Assert.Equal(PermanentFailureReason.EndpointDisabled,
            Assert.IsType<WebhookDeliveryResult.PermanentFailure>(Assert.Single(queuedRecord.Attempts).Result).Reason);

        _ = await reopened.DispatchAsync(healthy, new HealthTestEvent(6), WebhookPartitionKey.From(healthy), ct);
        Assert.False((await reopened.PingAsync(target, ct)).IsSuccess);
        await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(() => reopened.ReplayAsync(first.JobId, ct));
        deliverer.Success = true;
        Assert.True((await reopened.PingAsync(target, ct)).IsSuccess);
        await reopened.ReplayAsync(first.JobId, ct);
        transport.Jobs.Dequeue(); // The other endpoint was admitted during quarantine.
        await nextWorker.HandleAsync(transport.Jobs.Dequeue(), ct);
        Assert.Equal(WebhookJobStatus.Delivered, (await store.GetJobAsync(first.JobId, ct))?.Status);
    }

    private static ServiceProvider BuildProvider(SqliteConnection connection, WebhookEndpoint[] endpoints,
        FixtureTransport transport, FixtureDeliverer deliverer) {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddDbContext<HealthDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IWebhookTransport>(transport);
        services.AddWebhooks()
            .UseEntityFrameworkCoreStore<HealthDbContext>()
            .UseEntityFrameworkCoreEndpointHealth<HealthDbContext>(options => options.MaxConsecutivePermanentFailures = 2)
            .UseInMemoryEndpoints(endpoints)
            .UseDeliverer(deliverer)
            .RegisterEvent<HealthTestEvent>("health-test");
        return services.BuildServiceProvider();
    }

    public sealed record HealthTestEvent(int Number) : IWebhookEvent;

    public sealed class HealthDbContext(DbContextOptions<HealthDbContext> options) : DbContext(options) {
        protected override void OnModelCreating(ModelBuilder builder) =>
            builder.ApplyWebhooks().ApplyWebhookEndpointHealth();
    }

    private sealed class FixtureDeliverer : IWebhookDeliverer {
        public int SendCount { get; private set; }
        public bool Success { get; set; }

        public Task<WebhookDeliveryResult> DeliverAsync(WebhookDeliveryContext context, CancellationToken cancellationToken) {
            this.SendCount++;
            return Task.FromResult(this.Success ? new WebhookDeliveryResult.Delivered(204)
                : WebhookDeliveryResult.Permanent("Gone", 410, PermanentFailureReason.DestinationRejected));
        }
    }

    private sealed class FixtureTransport : IWebhookTransport {
        public Queue<WebhookDeliveryJob> Jobs { get; } = new();

        public Task EnqueueAsync(WebhookDeliveryJob job, CancellationToken cancellationToken) =>
            this.EnqueueAsync(job, null, cancellationToken);
        public Task EnqueueAsync(WebhookDeliveryJob job) => this.EnqueueAsync(job, CancellationToken.None);
        public Task EnqueueAsync(WebhookDeliveryJob job, TimeSpan? delay) => this.EnqueueAsync(job, delay, CancellationToken.None);
        public Task EnqueueAsync(WebhookDeliveryJob job, TimeSpan? delay, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            this.Jobs.Enqueue(job);
            return Task.CompletedTask;
        }
        public Task EnqueueBatchAsync(IReadOnlyList<WebhookDeliveryJob> jobs, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            foreach(WebhookDeliveryJob job in jobs) {
                this.Jobs.Enqueue(job);
            }
            return Task.CompletedTask;
        }
    }
}
