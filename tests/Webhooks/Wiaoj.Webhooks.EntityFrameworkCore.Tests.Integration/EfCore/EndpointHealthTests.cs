using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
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

    [Theory]
    [InlineData(429)]
    [InlineData(408)]
    public async Task ATransientDestinationOutcomeBreaksAConsecutivePermanentStreak(int statusCode) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);
        FixtureTransport transport = new();
        FixtureDeliverer deliverer = new();
        WebhookEndpoint endpoint = MakeEndpoint();
        await using ServiceProvider provider = BuildProvider(connection, [endpoint], transport, deliverer);
        await InitializeAsync(provider, ct);
        IWebhookDispatcher dispatcher = provider.GetRequiredService<IWebhookDispatcher>();
        IWebhookJobHandler worker = provider.GetRequiredService<IWebhookJobHandler>();

        async Task DispatchAndHandleAsync(WebhookDeliveryResult? result) {
            deliverer.NextResult = result;
            await dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(1), WebhookPartitionKey.From(endpoint.Id), ct);
            await worker.HandleAsync(transport.Jobs.Dequeue(), ct);
        }

        await DispatchAndHandleAsync(null);
        await DispatchAndHandleAsync(new WebhookDeliveryResult.TransientFailure("Transient destination response", statusCode));
        await DispatchAndHandleAsync(null);
        await DispatchAndHandleAsync(null);
        Assert.Equal(4, deliverer.SendCount);
        await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(() =>
            dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(1), WebhookPartitionKey.From(endpoint.Id), ct));
    }

    [Fact]
    public async Task FailedHealthReadsAreBoundedAndDoNotSendOrSilentlyDropDelivery() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);
        FixtureTransport transport = new();
        FixtureDeliverer deliverer = new() { Success = true };
        ControlledHealthStore health = new();
        WebhookEndpoint endpoint = MakeEndpoint();
        await using ServiceProvider provider = BuildProvider(connection, [endpoint], transport, deliverer, health);
        await InitializeAsync(provider, ct);
        IWebhookDispatcher dispatcher = provider.GetRequiredService<IWebhookDispatcher>();
        IWebhookJobHandler worker = provider.GetRequiredService<IWebhookJobHandler>();

        WebhookDeliveryHandle tracked = await dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(1), WebhookPartitionKey.From(endpoint.Id), ct);
        health.FailuresRemaining = 1;
        Assert.True((await worker.HandleAsync(transport.Jobs.Dequeue(), ct)).IsSuccess);

        WebhookDeliveryJob untracked = new(WebhookJobId.New(), endpoint.Id, WebhookPartitionKey.From(endpoint.Id),
            "health-test", new HealthTestEvent(2));
        health.FailuresRemaining = 2;
        Assert.True((await worker.HandleAsync(untracked, ct)).IsSuccess);
        Assert.Equal(2, deliverer.SendCount);

        WebhookDeliveryHandle unavailable = await dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(3), WebhookPartitionKey.From(endpoint.Id), ct);
        health.FailuresRemaining = 10;
        int before = health.ReadCount;
        WebhookDeliveryAttempt refused = await worker.HandleAsync(transport.Jobs.Dequeue(), ct);
        Assert.Equal(3, health.ReadCount - before);
        Assert.Equal(2, deliverer.SendCount);
        Assert.Equal(PermanentFailureReason.EndpointHealthUnavailable,
            Assert.IsType<WebhookDeliveryResult.PermanentFailure>(refused.Result).Reason);

        IWebhookStore store = provider.GetRequiredService<IWebhookStore>();
        Assert.Equal(WebhookJobStatus.Delivered, (await store.GetJobAsync(tracked.JobId, ct))?.Status);
        Assert.Equal(WebhookJobStatus.DeadLettered, (await store.GetJobAsync(unavailable.JobId, ct))?.Status);
        refused = await worker.HandleAsync(untracked, ct);
        Assert.Equal(PermanentFailureReason.EndpointHealthUnavailable,
            Assert.IsType<WebhookDeliveryResult.PermanentFailure>(refused.Result).Reason);
        Assert.Equal(2, deliverer.SendCount);
        Assert.Null(await store.GetJobAsync(untracked.Id, ct));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public async Task ElapsedQuarantineRequiresAnObservedFailureAtOrBeyondTheThreshold(int offsetTicks, bool shouldSuspend) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);
        FakeTimeProvider time = new();
        FixtureTransport transport = new();
        FixtureDeliverer deliverer = new() { NextResult = TemporarilyUnavailable() };
        WebhookEndpoint endpoint = MakeEndpoint();
        WebhookEndpointId idleId = new("idle");
        WebhookEndpoint idle = new(idleId, new Uri("https://idle.example.test/events"), endpoint.Secret);
        await using ServiceProvider provider = BuildProvider(connection, [endpoint, idle], transport, deliverer, null, time);
        await InitializeAsync(provider, ct);
        IWebhookDispatcher dispatcher = provider.GetRequiredService<IWebhookDispatcher>();
        IWebhookJobHandler worker = provider.GetRequiredService<IWebhookJobHandler>();

        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);
        time.Advance(TimeSpan.FromDays(7).Add(TimeSpan.FromTicks(offsetTicks)));

        // Crossing time alone must not reject admission. This failed send performs the transition.
        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);
        Assert.Equal(2, deliverer.SendCount);

        if(shouldSuspend) {
            await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(() =>
                dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(1), WebhookPartitionKey.From(endpoint.Id), ct));
            Assert.Empty(transport.Jobs);
        }
        else {
            await dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(1), WebhookPartitionKey.From(endpoint.Id), ct);
            Assert.Equal(endpoint.Id, transport.Jobs.Dequeue().EndpointId);
        }

        // A destination with no previous attempt is unaffected even after advancing beyond the entire window.
        time.Advance(TimeSpan.FromDays(7));
        await DispatchAndHandleAsync(dispatcher, worker, transport, idleId, ct);
        await dispatcher.DispatchAsync(idleId, new HealthTestEvent(1), WebhookPartitionKey.From(idleId), ct);
        Assert.Equal(idleId, Assert.Single(transport.Jobs).EndpointId);
    }

    [Fact]
    public async Task SuccessfulDeliveryResetsElapsedFailureWindow() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync(ct);
        FakeTimeProvider time = new();
        FixtureTransport transport = new();
        FixtureDeliverer deliverer = new() { NextResult = TemporarilyUnavailable() };
        WebhookEndpoint endpoint = MakeEndpoint();
        await using ServiceProvider provider = BuildProvider(connection, [endpoint], transport, deliverer, null, time);
        await InitializeAsync(provider, ct);
        IWebhookDispatcher dispatcher = provider.GetRequiredService<IWebhookDispatcher>();
        IWebhookJobHandler worker = provider.GetRequiredService<IWebhookJobHandler>();

        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);
        time.Advance(TimeSpan.FromDays(6));
        deliverer.NextResult = new WebhookDeliveryResult.Delivered(204);
        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);

        time.Advance(TimeSpan.FromDays(2));
        deliverer.NextResult = TemporarilyUnavailable();
        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);
        // Past the original threshold, but the successful send reset that failure window.
        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);
        time.Advance(TimeSpan.FromDays(7));
        await DispatchAndHandleAsync(dispatcher, worker, transport, endpoint.Id, ct);
        await Assert.ThrowsAsync<WebhookEndpointSuspendedException>(() =>
            dispatcher.DispatchAsync(endpoint.Id, new HealthTestEvent(1), WebhookPartitionKey.From(endpoint.Id), ct));
        Assert.Equal(5, deliverer.SendCount);
    }

    private static WebhookDeliveryResult TemporarilyUnavailable() =>
        new WebhookDeliveryResult.TransientFailure("Fixture destination unavailable", 503);

    private static async Task DispatchAndHandleAsync(IWebhookDispatcher dispatcher, IWebhookJobHandler worker,
        FixtureTransport transport, WebhookEndpointId endpointId, CancellationToken cancellationToken) {
        await dispatcher.DispatchAsync(endpointId, new HealthTestEvent(1), WebhookPartitionKey.From(endpointId), cancellationToken);
        await worker.HandleAsync(transport.Jobs.Dequeue(), cancellationToken);
    }

    private static async Task InitializeAsync(ServiceProvider provider, CancellationToken cancellationToken) {
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<HealthDbContext>().Database.EnsureCreatedAsync(cancellationToken);
    }

    private static WebhookEndpoint MakeEndpoint() =>
        new(new WebhookEndpointId("destination"), new Uri("https://fixture.example.test/events"),
            new FakeSecretProtector<WebhookSigningContext>().Protect("health-fixture-secret"));

    private sealed class ControlledHealthStore : IWebhookEndpointHealthStore {
        public int FailuresRemaining { get; set; }
        public int ReadCount { get; private set; }

        public ValueTask<WebhookEndpointHealth?> GetAsync(string destinationKey, CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            this.ReadCount++;
            if(this.FailuresRemaining > 0) {
                this.FailuresRemaining--;
                throw new IOException("Controlled health store outage.");
            }
            return ValueTask.FromResult<WebhookEndpointHealth?>(null);
        }

        public ValueTask<WebhookEndpointHealthUpdate> UpdateAsync(string destinationKey,
            Func<WebhookEndpointHealth?, WebhookEndpointHealth?> update, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new WebhookEndpointHealthUpdate(null, update(null)));
    }

    private static ServiceProvider BuildProvider(SqliteConnection connection, WebhookEndpoint[] endpoints,
        FixtureTransport transport, FixtureDeliverer deliverer, IWebhookEndpointHealthStore? healthStore = null,
        TimeProvider? timeProvider = null) {
        ServiceCollection services = new();
        services.AddLogging();
        if(timeProvider is not null) {
            services.AddSingleton(timeProvider);
        }
        services.AddDbContext<HealthDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<IWebhookTransport>(transport);
        services.AddWebhooks()
            .UseEntityFrameworkCoreStore<HealthDbContext>()
            .UseEntityFrameworkCoreEndpointHealth<HealthDbContext>(options => options.MaxConsecutivePermanentFailures = 2)
            .UseInMemoryEndpoints(endpoints)
            .UseDeliverer(deliverer)
            .RegisterEvent<HealthTestEvent>("health-test");
        if(healthStore is not null) {
            services.AddSingleton(healthStore);
        }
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
        public WebhookDeliveryResult? NextResult { get; set; }

        public Task<WebhookDeliveryResult> DeliverAsync(WebhookDeliveryContext context, CancellationToken cancellationToken) {
            this.SendCount++;
            return Task.FromResult(this.NextResult ?? (this.Success ? new WebhookDeliveryResult.Delivered(204)
                : WebhookDeliveryResult.Permanent("Gone", 410, PermanentFailureReason.DestinationRejected)));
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
