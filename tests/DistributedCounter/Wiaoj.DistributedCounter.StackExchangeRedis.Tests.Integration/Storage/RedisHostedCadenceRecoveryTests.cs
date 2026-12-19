using System.Net;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Component", "Redis")]
public sealed class RedisHostedCadenceRecoveryTests(RedisTestFixture fixture) {
    private static readonly CounterExpiry Expiry = CounterExpiry.FromMinutes(3);

    [Fact]
    public async Task Independent_host_timers_converge_and_resume_confirmed_unsent_work_on_the_next_tick() {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        CancellationToken ct = timeout.Token;
        ConfigurationOptions direct = ConfigurationOptions.Parse(fixture.ConnectionString);
        IPEndPoint endpoint = RedisCounterProcessWorker.LoopbackEndpoint(direct);
        ConfigurationOptions behindRelay = ConfigurationOptions.Parse(fixture.ConnectionString);
        await using RedisTestRelay relay = new(endpoint);
        behindRelay.EndPoints.Clear();
        behindRelay.EndPoints.Add(IPAddress.Loopback, relay.Port);
        behindRelay.BacklogPolicy = BacklogPolicy.FailFast;
        behindRelay.ReconnectRetryPolicy = new LinearRetry(100);

        await using ConnectionMultiplexer first = await ConnectionMultiplexer.ConnectAsync(behindRelay).WaitAsync(ct);
        await using ConnectionMultiplexer second = await ConnectionMultiplexer.ConnectAsync(direct).WaitAsync(ct);
        await using ConnectionMultiplexer third = await ConnectionMultiplexer.ConnectAsync(direct).WaitAsync(ct);

        string name = Guid.NewGuid().ToString("N");
        await using CadenceNode a = new(first, name, TimeSpan.FromSeconds(1));
        await using CadenceNode b = new(second, name, TimeSpan.FromSeconds(3));
        await using CadenceNode c = new(third, name, TimeSpan.FromSeconds(5));
        CadenceNode[] nodes = [a, b, c];
        CounterKey key = a.Counter.Key;
        RedisCounterStorage observer = new(fixture.Connection);

        bool stopped = false;
        try {
            Assert.All(nodes, node => Assert.Equal(key, node.Counter.Key));
            Assert.All(await Task.WhenAll(nodes.Select(node => node.Counter.GetValueAsync(ct).AsTask())),
                initial => Assert.Equal(0L, initial.Value));
            await Task.WhenAll(nodes.Select(node => node.StartAsync(ct)));

            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int[] steps = [1_000, 3_000, 6_000];
            Task[] writers = [.. nodes.Select((node, index) => Task.Run(async () => {
                await start.Task.WaitAsync(ct);
                for(int i = 0; i < steps[index]; i++)
                    await node.Counter.IncrementAsync(1, Expiry, ct);
            }, ct))];
            start.SetResult();
            await Task.WhenAll(writers);

            // Advancing each clock to just before its own schedule must not admit a tick.
            foreach(CadenceNode node in nodes) node.BeforeFirstTick();
            Assert.Equal(0L, (await observer.GetAsync(key, ct)).Value);

            await a.FirstTickAsync(ct);
            Assert.Equal(1_000L, (await observer.GetAsync(key, ct)).Value);
            await b.FirstTickAsync(ct);
            Assert.Equal(4_000L, (await observer.GetAsync(key, ct)).Value);
            await c.FirstTickAsync(ct);
            Assert.Equal(10_000L, (await observer.GetAsync(key, ct)).Value);

            // Only the first connection is cut. Wait for its own disconnected observation before
            // the real hosted worker attempts a batch; this is known non-dispatch, not a lost ACK.
            await a.Counter.IncrementAsync(11, Expiry, ct);
            relay.Partition();
            await WaitConnectionStateAsync(first, connected: false, ct);
            Assert.Equal(FlushOutcome.ConnectionFailure, await a.NextTickAsync(ct));
            Assert.Equal(1_011L, (await a.Counter.GetValueAsync(ct)).Value);
            Assert.Equal(10_000L, (await observer.GetAsync(key, ct)).Value);

            await a.Counter.IncrementAsync(3, CounterExpiry.Infinite, ct);
            await b.Counter.IncrementAsync(2, Expiry, ct);
            Assert.Equal(FlushOutcome.Completed, await b.NextTickAsync(ct));
            Assert.Equal(10_002L, (await observer.GetAsync(key, ct)).Value);
            Assert.True(third.IsConnected);

            relay.Restore();
            await WaitConnectionStateAsync(first, connected: true, ct);
            Assert.Equal(FlushOutcome.Completed, await a.NextTickAsync(ct));
            Assert.Equal(10_016L, (await observer.GetAsync(key, ct)).Value);
            Assert.Equal(10_016L, (await a.Counter.GetValueAsync(ct)).Value);

            // The cached local base does not magically refresh on an idle tick. A deliberate
            // zero-delta update with expiry provides each lagging node a real ACK and base value.
            foreach(CadenceNode node in new[] { b, c }) {
                await node.Counter.IncrementAsync(0, Expiry, ct);
                Assert.Equal(FlushOutcome.Completed, await node.NextTickAsync(ct));
                Assert.Equal(10_016L, (await node.Counter.GetValueAsync(ct)).Value);
            }
            Assert.All(nodes, node => Assert.True(node.DriftCount > 0));
            Assert.Equal(10_016L, (await observer.GetAsync(key, ct)).Value);
            TimeSpan ttl = Assert.IsType<TimeSpan>(await observer.GetTtlAsync(key, ct));
            Assert.InRange(ttl, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(3));

            await Task.WhenAll(nodes.Select(node => node.StopAsync(ct)));
            stopped = true;
            Assert.Equal(10_016L, (await observer.GetAsync(key, ct)).Value);
        }
        finally {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(8));
            try {
                if(!stopped) {
                    relay.Restore();
                    await Task.WhenAll(nodes.Select(node => node.StopAsync(cleanup.Token)));
                }
            }
            finally { await observer.DeleteAsync(key, cleanup.Token); }
        }
    }

    private static async Task WaitConnectionStateAsync(IConnectionMultiplexer connection, bool connected,
        CancellationToken cancellationToken) {
        while(connection.IsConnected != connected)
            await Task.Delay(TimeSpan.FromMilliseconds(20), cancellationToken);
    }

    private enum FlushOutcome { Completed, ConnectionFailure, UnexpectedFailure }

    private sealed class CadenceNode : IAsyncDisposable {
        private static readonly TimeSpan LastStep = TimeSpan.FromMilliseconds(1);
        private readonly CadenceClock _clock = new();
        private readonly FlushWitness _witness = new();
        private readonly ServiceProvider _services;
        private readonly IHostedService _worker;
        private readonly TimeSpan _period;

        internal IDistributedCounter Counter { get; }
        internal int DriftCount => this._witness.DriftCount;

        internal CadenceNode(IConnectionMultiplexer connection, string name, TimeSpan period) {
            this._period = period;
            IServiceCollection services = new ServiceCollection();
            services.AddSingleton(connection);
            services.AddSingleton<TimeProvider>(this._clock);
            services.AddSingleton(this._witness);
            services.AddSingleton(typeof(ILogger<>), typeof(WitnessLogger<>));
            services.AddDistributedCounter(builder => {
                builder.Configure(options => options.AutoFlushInterval = period);
                builder.UseRedisConnection();
                builder.AddBufferedCounter<CadenceTag>();
                builder.AddAutoFlush();
            });
            this._services = services.BuildServiceProvider();
            this._worker = Assert.Single(this._services.GetServices<IHostedService>());
            this.Counter = this._services.GetRequiredService<IDistributedCounter<CadenceTag>>().ForKey(name);
        }

        internal async Task StartAsync(CancellationToken cancellationToken) {
            await this._worker.StartAsync(cancellationToken);
            Assert.Equal(this._period, await this._clock.Ready.Task.WaitAsync(cancellationToken));
        }

        internal void BeforeFirstTick() => this._clock.Advance(this._period - LastStep);

        internal async Task FirstTickAsync(CancellationToken cancellationToken) {
            this._clock.Advance(LastStep);
            Assert.Equal(FlushOutcome.Completed, await this._witness.Outcomes.Reader.ReadAsync(cancellationToken));
        }

        internal async Task<FlushOutcome> NextTickAsync(CancellationToken cancellationToken) {
            this._clock.Advance(this._period);
            return await this._witness.Outcomes.Reader.ReadAsync(cancellationToken);
        }

        internal Task StopAsync(CancellationToken cancellationToken) => this._worker.StopAsync(cancellationToken);

        public ValueTask DisposeAsync() => this._services.DisposeAsync();
    }

    private sealed class CadenceClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        internal TaskCompletionSource<TimeSpan> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override DateTimeOffset GetUtcNow() => this._clock.GetUtcNow();
        public override long GetTimestamp() => this._clock.GetTimestamp();
        public override long TimestampFrequency => this._clock.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            ITimer timer = this._clock.CreateTimer(callback, state, dueTime, period);
            if(dueTime == period && period > TimeSpan.Zero) this.Ready.TrySetResult(period);
            return timer;
        }

        internal void Advance(TimeSpan by) => this._clock.Advance(by);
    }

    private sealed class FlushWitness {
        private int _drift;
        internal int DriftCount => Volatile.Read(ref this._drift);
        internal Channel<FlushOutcome> Outcomes { get; } = Channel.CreateUnbounded<FlushOutcome>();

        internal void Record(EventId id, Exception? exception) {
            // Signals are emitted after FinishFlush releases and records every owned key.
            if(id.Id == 102) Interlocked.Increment(ref this._drift);
            if(id.Id == 101) this.Outcomes.Writer.TryWrite(FlushOutcome.Completed);
            if(id.Id == 201)
                this.Outcomes.Writer.TryWrite(exception is RedisConnectionException
                    ? FlushOutcome.ConnectionFailure : FlushOutcome.UnexpectedFailure);
        }
    }

    private sealed class WitnessLogger<T> : ILogger<T> {
        private readonly FlushWitness _witness;

        public WitnessLogger(FlushWitness witness) => this._witness = witness;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => this._witness.Record(eventId, exception);
    }

    private sealed class CadenceTag;
}
