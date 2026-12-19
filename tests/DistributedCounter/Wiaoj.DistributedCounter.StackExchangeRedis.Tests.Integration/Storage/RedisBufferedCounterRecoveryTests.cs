using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using System.Net;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Component", "Redis")]
public sealed class RedisBufferedCounterRecoveryTests(RedisTestFixture fixture) {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CounterExpiry Expiry = CounterExpiry.FromMinutes(3);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);
    private readonly RedisCounterStorage _observer = new(fixture.Connection);

    [Fact]
    public async Task Three_independent_providers_settle_to_the_redis_total_on_their_next_acknowledged_update() {
        await using ConnectionMultiplexer first = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        await using ConnectionMultiplexer second = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        await using ConnectionMultiplexer third = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        await using ServiceProvider a = BuildNode(first);
        await using ServiceProvider b = BuildNode(second);
        await using ServiceProvider c = BuildNode(third);

        string name = Guid.NewGuid().ToString("N");
        IDistributedCounter[] counters = [GetCounter(a, name), GetCounter(b, name), GetCounter(c, name)];
        IDistributedCounterService[] services = [GetService(a), GetService(b), GetService(c)];
        CounterKey key = counters[0].Key;
        Assert.All(counters, counter => Assert.Equal(key, counter.Key));

        try {
            foreach(IDistributedCounter counter in counters) Assert.Equal(0, (await counter.GetValueAsync(Ct)).Value);
            int[] writes = [1_000, 3_000, 6_000];
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task[] writers = [.. counters.Select((counter, index) => Task.Run(async () => {
                await start.Task.WaitAsync(Ct);
                for(int i = 0; i < writes[index]; i++) {
                    await counter.IncrementAsync(1, Expiry, Ct);
                    // Use different deterministic flush boundaries, without timer timing assertions.
                    if((i + 1) % (401 + index * 302) == 0) await services[index].FlushAllAsync(Ct);
                }
            }, Ct))];
            start.SetResult();
            await Task.WhenAll(writers);
            await Task.WhenAll(services.Select(service => service.FlushAllAsync(Ct).AsTask()));

            Assert.Equal(10_000, (await this._observer.GetAsync(key, Ct)).Value);

            // A buffered read is a cached estimate. A new acknowledged update (zero delta
            // with an explicit expiry) is enough to refresh the base without changing Redis's value.
            for(int index = 0; index < counters.Length; index++) {
                await counters[index].IncrementAsync(0, Expiry, Ct);
                await services[index].FlushAllAsync(Ct);
                Assert.Equal(10_000, (await counters[index].GetValueAsync(Ct)).Value);
            }
            Assert.Equal(10_000, (await this._observer.GetAsync(key, Ct)).Value);
            await this.AssertTtlAsync(key);
        }
        finally { await this._observer.DeleteAsync(key, CancellationToken.None); }
    }

    [Fact]
    public async Task Partition_before_dispatch_requeues_the_delta_and_expiry_until_the_same_node_reconnects() {
        ConfigurationOptions settings = CreateRelaySettings(fixture.ConnectionString, out IPEndPoint endpoint);
        await using RedisTestRelay relay = new(endpoint);
        settings.EndPoints.Add(IPAddress.Loopback, relay.Port);
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(settings);
        await using ServiceProvider node = BuildNode(connection);
        IDistributedCounter counter = GetCounter(node, Guid.NewGuid().ToString("N"));
        IDistributedCounterService service = GetService(node);
        CounterKey key = counter.Key;

        try {
            await counter.IncrementAsync(11, Expiry, Ct);
            relay.Partition();
            await UntilAsync(() => Task.FromResult(!connection.IsConnected));

            await Assert.ThrowsAsync<RedisConnectionException>(() => service.FlushAllAsync(Ct).AsTask());
            Assert.Equal(11, (await counter.GetValueAsync(Ct)).Value);
            Assert.Equal(0, (await this._observer.GetAsync(key, Ct)).Value);
            Assert.Null(await this._observer.GetTtlAsync(key, Ct));
            await counter.IncrementAsync(3, CounterExpiry.Infinite, Ct);

            relay.Restore();
            await UntilAsync(() => Task.FromResult(connection.IsConnected));
            await service.FlushAllAsync(Ct);
            await service.FlushAllAsync(Ct);
            Assert.Equal(14, (await this._observer.GetAsync(key, Ct)).Value);
            Assert.Equal(14, (await counter.GetValueAsync(Ct)).Value);
            await this.AssertTtlAsync(key);
        }
        finally { await this._observer.DeleteAsync(key, CancellationToken.None); }
    }

    [Fact]
    public async Task Applied_update_without_acknowledgement_is_quarantined_and_not_blindly_replayed() {
        ConfigurationOptions settings = CreateRelaySettings(fixture.ConnectionString, out IPEndPoint endpoint);
        await using RedisTestRelay relay = new(endpoint);
        settings.EndPoints.Add(IPAddress.Loopback, relay.Port);
        await using ConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(settings);
        await using ServiceProvider node = BuildNode(connection);
        IDistributedCounter counter = GetCounter(node, Guid.NewGuid().ToString("N"));
        IDistributedCounterService service = GetService(node);
        CounterKey key = counter.Key;

        try {
            await counter.IncrementAsync(7, Expiry, Ct);
            relay.SuppressReplies();
            Task flush = service.FlushAllAsync(Ct).AsTask();
            try {
                await UntilAsync(async () => (await this._observer.GetAsync(key, Ct)).Value == 7);
                Assert.False(flush.IsCompleted);
            }
            finally { relay.Partition(); }
            await Assert.ThrowsAnyAsync<RedisException>(() => flush.WaitAsync(Deadline, Ct));
            await this.AssertTtlAsync(key);

            relay.Restore();
            await UntilAsync(() => Task.FromResult(connection.IsConnected));
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.FlushAllAsync(Ct).AsTask());
            await Assert.ThrowsAsync<InvalidOperationException>(() => counter.GetValueAsync(Ct).AsTask());
            Assert.Equal(7, (await this._observer.GetAsync(key, Ct)).Value);

            // This isolated key has a single writer; the confirmed read supplies an explicit
            // reconciliation value. Production callers must coordinate writers before replacing.
            long confirmed = (await this._observer.GetAsync(key, Ct)).Value;
            await counter.SetAsync(confirmed, Expiry, Ct);
            await counter.IncrementAsync(2, CounterExpiry.Infinite, Ct);
            await service.FlushAllAsync(Ct);
            Assert.Equal(9, (await this._observer.GetAsync(key, Ct)).Value);
            await this.AssertTtlAsync(key);
        }
        finally { await this._observer.DeleteAsync(key, CancellationToken.None); }
    }

    private async Task AssertTtlAsync(CounterKey key) {
        TimeSpan ttl = Assert.IsType<TimeSpan>(await this._observer.GetTtlAsync(key, Ct));
        Assert.InRange(ttl, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(3));
    }

    private static ServiceProvider BuildNode(IConnectionMultiplexer connection) {
        IServiceCollection services = new ServiceCollection();
        services.AddSingleton(connection);
        services.AddDistributedCounter(builder => {
            builder.UseRedisConnection();
            builder.AddBufferedCounter<RecoveryTag>();
        });
        return services.BuildServiceProvider();
    }

    private static IDistributedCounter GetCounter(ServiceProvider node, string name) =>
        node.GetRequiredService<IDistributedCounter<RecoveryTag>>().ForKey(name);

    private static IDistributedCounterService GetService(ServiceProvider node) =>
        node.GetRequiredService<IDistributedCounterService>();

    private static ConfigurationOptions CreateRelaySettings(string connectionString, out IPEndPoint endpoint) {
        ConfigurationOptions settings = ConfigurationOptions.Parse(connectionString);
        endpoint = Assert.Single(settings.EndPoints) switch {
            IPEndPoint address when IPAddress.IsLoopback(address.Address) => address,
            DnsEndPoint dns when StringComparer.OrdinalIgnoreCase.Equals(dns.Host, "localhost") => new(IPAddress.Loopback, dns.Port),
            _ => throw new InvalidOperationException("These tests require a single loopback test Redis endpoint.")
        };
        settings.EndPoints.Clear();
        // The independent observation must time out before the Redis command. A lost
        // reply should be demonstrated by cutting the socket, not a shorter client timer.
        settings.AsyncTimeout = (int)(Deadline * 2).TotalMilliseconds;
        settings.ReconnectRetryPolicy = new LinearRetry(100);
        settings.BacklogPolicy = BacklogPolicy.FailFast;
        return settings;
    }

    private static async Task UntilAsync(Func<Task<bool>> condition) {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        deadline.CancelAfter(Deadline);
        while(!await condition().WaitAsync(deadline.Token)) {
            await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
        }
    }

    private sealed class RecoveryTag;
}
