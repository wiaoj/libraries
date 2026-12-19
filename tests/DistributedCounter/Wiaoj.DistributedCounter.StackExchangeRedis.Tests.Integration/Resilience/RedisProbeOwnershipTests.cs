using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;
using Wiaoj.Resilience;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Resilience;

[Collection(RedisTestCollection.Name)]
public sealed class RedisProbeOwnershipTests(RedisTestFixture fixture) {
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Shared_backend_keeps_capacity_after_partial_composite_failures(bool sampling, int capacity) {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 9, 10, 1, 2, 3, TimeSpan.Zero).AddTicks(1));
        await using ServiceProvider first = this.CreateProvider(clock);
        await using ServiceProvider second = this.CreateProvider(clock);
        string prefix = $"probe-contract:{Guid.NewGuid():N}:";
        ICircuitBreaker firstNode = Create(first.GetRequiredService<IDistributedCounterFactory>(), clock, prefix, sampling, capacity);
        ICircuitBreaker secondNode = Create(second.GetRequiredService<IDistributedCounterFactory>(), clock, prefix, sampling, capacity);
        const string key = "logical-key";
        await Trip(firstNode, key);
        clock.Advance(Duration);

        int calls = 0;
        var denying = new ScriptedTier(token => {
            token.ThrowIfCancellationRequested();
            calls++;
            return ValueTask.FromResult(CircuitExecutionDecision.Denied(TimeSpan.FromSeconds(4)));
        });
        var composite = new CompositeCircuitBreaker(new ResilientCircuitBreaker(firstNode), denying);
        for(int i = 0; i < 64; i++) {
            var result = await composite.TryAcquireAsync(key, Ct);
            Assert.False(result.IsAllowed);
            Assert.Equal(TimeSpan.FromSeconds(4), result.RetryAfter);
        }

        Assert.Equal(64, calls);
        CircuitExecutionDecision[] candidates = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(i => (i % 2 == 0 ? firstNode : secondNode).TryAcquireAsync(key, Ct).AsTask()));
        Assert.Equal(capacity, candidates.Count(a => a.IsAllowed && a.State == CircuitState.HalfOpen));
        Assert.All(candidates.Where(a => !a.IsAllowed), a => Assert.Equal(CircuitState.Open, a.State));
        Assert.Equal(CircuitState.Closed, (await secondNode.TryAcquireAsync("other", Ct)).State);
    }

    [Fact]
    public async Task Old_owner_cannot_release_replacement_in_the_same_redis_slot() {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 9, 10, 1, 2, 3, TimeSpan.Zero).AddTicks(1));
        await using ServiceProvider first = this.CreateProvider(clock);
        await using ServiceProvider second = this.CreateProvider(clock);
        string prefix = $"probe-contract:{Guid.NewGuid():N}:";
        RecordingFactory recording = new(first.GetRequiredService<IDistributedCounterFactory>());
        ICircuitBreaker firstNode = Create(recording, clock, prefix, false, 1);
        ICircuitBreaker secondNode = Create(second.GetRequiredService<IDistributedCounterFactory>(), clock, prefix, false, 1);
        const string key = "logical-key";
        await Trip(firstNode, key);
        clock.Advance(Duration);

        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource continueLater = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var composite = new CompositeCircuitBreaker(new CompositeCircuitBreaker(firstNode), new ScriptedTier(async token => {
            entered.TrySetResult();
            await continueLater.Task.WaitAsync(token);
            return CircuitExecutionDecision.Denied(TimeSpan.FromSeconds(4));
        }));
        var pending = composite.TryAcquireAsync(key, Ct).AsTask();
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.False((await secondNode.TryAcquireAsync(key, Ct)).IsAllowed);
            string slot = Assert.IsType<string>(recording.SlotKey);
            // Simulate expiry of this owned ephemeral lease without advancing the circuit generation.
            Assert.True(await fixture.Connection.GetDatabase().KeyDeleteAsync(slot));
            Assert.Equal(CircuitState.HalfOpen, (await secondNode.TryAcquireAsync(key, Ct)).State);
        } finally {
            continueLater.TrySetResult();
        }

        var denied = await pending.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.False(denied.IsAllowed);
        Assert.Equal(TimeSpan.FromSeconds(4), denied.RetryAfter);
        Assert.False((await firstNode.TryAcquireAsync(key, Ct)).IsAllowed);
        Assert.False((await secondNode.TryAcquireAsync(key, Ct)).IsAllowed);
    }

    private ServiceProvider CreateProvider(TimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton(clock);
        services.AddDistributedCounter(c => c.UseRedisConnection(fixture.Connection));
        return services.BuildServiceProvider();
    }

    private static ICircuitBreaker Create(IDistributedCounterFactory factory, TimeProvider clock, string prefix, bool sampling, int capacity) =>
        sampling
            ? new SamplingWindowCircuitBreaker(factory, new() {
                KeyPrefix = prefix, BreakDuration = Duration, SamplingWindow = Duration,
                MinimumThroughput = 2, FailureRateThreshold = 0.5, PermittedNumberOfCallsInHalfOpenState = capacity
            }, clock, NullLogger<SamplingWindowCircuitBreaker>.Instance)
            : new ConsecutiveFailuresCircuitBreaker(factory, new() {
                KeyPrefix = prefix, BreakDuration = Duration, FailureThreshold = 2
            }, clock, NullLogger<ConsecutiveFailuresCircuitBreaker>.Instance);

    private static async Task Trip(ICircuitBreaker breaker, string key) {
        await breaker.OnFailureAsync(key, Ct);
        await breaker.OnFailureAsync(key, Ct);
    }

    private sealed class ScriptedTier(Func<CancellationToken, ValueTask<CircuitExecutionDecision>> run) : ICircuitBreaker {
        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) => run(cancellationToken);
        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) => ValueTask.FromResult(CircuitState.Closed);
        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Unexpected downstream outcome.");
        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Unexpected downstream outcome.");
    }

    private sealed class RecordingFactory(IDistributedCounterFactory inner) : IDistributedCounterFactory {
        public string? SlotKey { get; private set; }
        public IDistributedCounter Create(string name) => inner.Create(name);
        public IDistributedCounter Create<TTag>() where TTag : notnull => inner.Create<TTag>();
        public IDistributedCounter Create<TKey>(string name, TKey key) where TKey : notnull => inner.Create(name, key);
        public IDistributedCounter Create<TTag, TKey>(TKey key) where TTag : notnull where TKey : notnull {
            IDistributedCounter counter = inner.Create<TTag, TKey>(key);
            if(key is string value && value.EndsWith(":lease:v2:0", StringComparison.Ordinal)) {
                this.SlotKey = counter.Key.Value;
            }
            return counter;
        }
    }
}
