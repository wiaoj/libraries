using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Component", "Redis")]
public sealed class RedisHostedShutdownTests(RedisTestFixture fixture) {
    [Fact]
    public async Task Graceful_host_stop_flushes_buffered_increment_and_expiry_to_redis_before_disposal() {
        using CancellationTokenSource testDeadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        testDeadline.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken ct = testDeadline.Token;
        TimeSpan shutdownTimeout = TimeSpan.FromSeconds(8);
        IDatabase observer = fixture.Connection.GetDatabase();
        string? key = null;

        HostApplicationBuilder builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = shutdownTimeout);
        builder.Services.AddDistributedCounter(counter => {
            counter.Configure(options => {
                options.AutoFlushInterval = TimeSpan.FromHours(1);
                options.GlobalKeyPrefix = $"wiaoj:shutdown-test:{Guid.NewGuid():N}:";
            });
            counter.UseRedisConnection(fixture.ConnectionString);
            counter.AddBufferedCounter<ShutdownTag>();
            counter.AddAutoFlush();
        });

        try {
            using IHost host = builder.Build();
            IDistributedCounter counter = host.Services.GetRequiredService<IDistributedCounter<ShutdownTag>>().ForKey("buffered");
            key = counter.Key.Value;
            bool stopped = false;
            try {
                await host.StartAsync(ct).WaitAsync(ct);
                await counter.IncrementAsync(17, CounterExpiry.FromMinutes(3), ct);
                Assert.Equal(17L, (await counter.GetValueAsync(ct)).Value);
                // Never advance the worker clock: no cadence tick can write this key.
                Assert.False((await observer.StringGetAsync(key).WaitAsync(ct)).HasValue);

                await host.StopAsync(ct).WaitAsync(shutdownTimeout, ct);
                stopped = true;

                Assert.Equal((RedisValue)17L, await observer.StringGetAsync(key).WaitAsync(ct));
                TimeSpan ttl = Assert.IsType<TimeSpan>(await observer.KeyTimeToLiveAsync(key).WaitAsync(ct));
                Assert.InRange(ttl, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(3));
            }
            finally {
                if(!stopped) {
                    using CancellationTokenSource cleanup = new(shutdownTimeout);
                    await host.StopAsync(cleanup.Token).WaitAsync(shutdownTimeout);
                }
            }
        }
        finally {
            if(key is not null) {
                await observer.KeyDeleteAsync(key).WaitAsync(shutdownTimeout);
            }
        }
    }

    private readonly struct ShutdownTag;
}
