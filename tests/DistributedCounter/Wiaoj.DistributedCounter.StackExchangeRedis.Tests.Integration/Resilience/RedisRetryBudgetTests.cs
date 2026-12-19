using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Wiaoj.Primitives;
using Wiaoj.Resilience;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Resilience;

[Collection(RedisTestCollection.Name)]
public sealed class RedisRetryBudgetTests(RedisTestFixture fixture) {
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    [Fact]
    public async Task Two_providers_share_atomic_retry_admission_without_charging_initial_requests() {
        const int capacity = 5;
        const int requests = 32;
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using IConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        await using ServiceProvider first = CreateProvider(fixture.Connection);
        await using ServiceProvider second = CreateProvider(connection);
        ICounterStorage firstStorage = first.GetRequiredService<ICounterStorage>();
        ICounterStorage secondStorage = second.GetRequiredService<ICounterStorage>();
        Assert.NotSame(firstStorage, secondStorage);
        CounterKey key = new($"test-retry-budget:{Guid.NewGuid():N}");

        RetryStrategy firstRetry = CreateRetry(firstStorage, key, capacity);
        RetryStrategy secondRetry = CreateRetry(secondStorage, key, capacity);
        TaskCompletionSource allEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int initialCount = 0;
        int retryCount = 0;

        try {
            Task<int>[] candidates = Enumerable.Range(0, requests).Select(i => {
                RetryStrategy retry = i % 2 == 0 ? firstRetry : secondRetry;
                int attempts = 0;
                return retry.ExecuteAsync("catalog", async token => {
                    if(++attempts == 1) {
                        if(Interlocked.Increment(ref initialCount) == requests) {
                            allEntered.TrySetResult();
                        }
                        await allEntered.Task.WaitAsync(token);
                        return 503;
                    }
                    Interlocked.Increment(ref retryCount);
                    return 200;
                }, status => status == 503, ct).AsTask();
            }).ToArray();

            int[] results = await Task.WhenAll(candidates).WaitAsync(TimeSpan.FromSeconds(15), ct);
            Assert.Equal(requests, initialCount);
            Assert.Equal(capacity, retryCount);
            Assert.Equal(capacity, results.Count(static result => result == 200));
            Assert.Equal(requests - capacity, results.Count(static result => result == 503));
            Assert.Equal(new CounterValue(capacity), await secondStorage.GetAsync(key, ct));
            Assert.InRange(Assert.IsType<TimeSpan>(await secondStorage.GetTtlAsync(key, ct)), TimeSpan.FromSeconds(90), Window);
        } finally {
            await firstStorage.DeleteAsync(key, CancellationToken.None);
        }
    }

    [Fact]
    public async Task Disconnected_storage_cannot_authorize_a_retry_or_replace_the_operation_failure() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using IConnectionMultiplexer connection = await ConnectionMultiplexer.ConnectAsync(fixture.ConnectionString);
        await using ServiceProvider provider = CreateProvider(connection);
        ICounterStorage storage = provider.GetRequiredService<ICounterStorage>();
        CounterKey key = new($"test-retry-budget:{Guid.NewGuid():N}");
        await connection.CloseAsync(allowCommandsToComplete: false);

        RetryStrategy retry = CreateRetry(storage, key, 1);
        InvalidOperationException original = new("catalog backend failed");
        int calls = 0;
        Assert.Same(original, await Assert.ThrowsAsync<InvalidOperationException>(() => retry.ExecuteAsync("catalog", _ => {
            calls++;
            return ValueTask.FromException(original);
        }, ct).AsTask()));
        Assert.Equal(1, calls);
        Assert.False(await retry.ExecuteAsync("catalog", _ => ValueTask.FromResult(false), ct));
    }

    private static RetryStrategy CreateRetry(ICounterStorage storage, CounterKey key, int capacity) {
        RetryOptions options = new() { Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
        options.UseRetryBudget(RetryBudget.Distributed(storage, key, capacity, Window));
        return new RetryStrategy(options);
    }

    private static ServiceProvider CreateProvider(IConnectionMultiplexer connection) {
        ServiceCollection services = new();
        services.AddDistributedCounter(counter => counter.UseRedisConnection(connection));
        return services.BuildServiceProvider();
    }
}
