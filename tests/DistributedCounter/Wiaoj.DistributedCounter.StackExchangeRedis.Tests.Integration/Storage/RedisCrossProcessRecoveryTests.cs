using System.Globalization;
using System.Net;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Internal;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Collection(RedisTestCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Component", "Redis")]
public sealed class RedisCrossProcessRecoveryTests(RedisTestFixture fixture) {
    [Fact]
    public async Task Three_processes_converge_and_only_the_partitioned_child_reconciles_its_ambiguous_write() {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        RedisCounterStorage observer = new(fixture.Connection);
        ConfigurationOptions relayOptions = ConfigurationOptions.Parse(fixture.ConnectionString);
        IPEndPoint endpoint = RedisCounterProcessWorker.LoopbackEndpoint(relayOptions);
        await using RedisTestRelay relay = new(endpoint);
        relayOptions.EndPoints.Clear();
        relayOptions.EndPoints.Add(IPAddress.Loopback, relay.Port);
        string counterName = Guid.NewGuid().ToString("N");
        CounterKey? cleanup = null;

        try {
            await using RedisCounterChild faulted = RedisCounterChild.Start();
            await using RedisCounterChild second = RedisCounterChild.Start();
            await using RedisCounterChild third = RedisCounterChild.Start();
            RedisCounterChild[] nodes = [faulted, second, third];
            string[] ready = await Task.WhenAll(
                faulted.InitializeAsync(relayOptions.ToString(includePassword: true), counterName, ct),
                second.InitializeAsync(fixture.ConnectionString, counterName, ct),
                third.InitializeAsync(fixture.ConnectionString, counterName, ct));

            string[] keys = ready.Select(line => line.Split('\t')[1]).ToArray();
            CounterKey key = keys[0];
            cleanup = key;
            Assert.All(keys, value => Assert.Equal(key.Value, value));
            int[] pids = ready.Select(line => int.Parse(line.Split('\t')[0], CultureInfo.InvariantCulture)).ToArray();
            Assert.Equal(3, pids.Distinct().Count());
            Assert.DoesNotContain(Environment.ProcessId, pids);
            Assert.Equal(nodes.Select(node => node.Id).ToArray(), pids);

            // No process begins work until all three have loaded the initial value.
            await Task.WhenAll(faulted.SendAsync("work 1000 401", ct), second.SendAsync("work 3000 703", ct),
                third.SendAsync("work 6000 1005", ct));
            Assert.All(await Task.WhenAll(nodes.Select(node => node.ReceiveAsync(ct))), reply => Assert.Equal("ok", reply));
            Assert.Equal(10_000, (await observer.GetAsync(key, ct)).Value);
            await AssertViewsAsync(nodes, "10000", ct);

            // Confirmed non-dispatch: wait for the child's own connection-loss observation.
            Assert.Equal("ok", await faulted.ExchangeAsync("add 11 ttl", ct));
            relay.Partition();
            Assert.Equal("ok", await faulted.ExchangeAsync("down", ct));
            Assert.Equal("redis-error:RedisConnectionException", await faulted.ExchangeAsync("flush", ct));
            Assert.Equal("10011", await faulted.ExchangeAsync("value", ct));
            Assert.Equal(10_000, (await observer.GetAsync(key, ct)).Value);
            Assert.Equal("ok", await second.ExchangeAsync("up", ct));
            Assert.Equal("ok", await third.ExchangeAsync("up", ct));
            Assert.Equal("ok", await faulted.ExchangeAsync("add 3 infinite", ct));
            relay.Restore();
            Assert.Equal("ok", await faulted.ExchangeAsync("up", ct));
            Assert.Equal("ok", await faulted.ExchangeAsync("flush", ct));
            Assert.Equal("ok", await faulted.ExchangeAsync("flush", ct));
            Assert.Equal(10_014, (await observer.GetAsync(key, ct)).Value);

            // The real store observes the mutation while the child still awaits a reply.
            Assert.Equal("ok", await faulted.ExchangeAsync("add 7 ttl", ct));
            relay.SuppressReplies();
            await faulted.SendAsync("flush", ct);
            Task<string> lostReply = faulted.ReceiveAsync(ct);
            try {
                using CancellationTokenSource observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                observation.CancelAfter(TimeSpan.FromSeconds(15));
                while((await observer.GetAsync(key, observation.Token).AsTask().WaitAsync(observation.Token)).Value != 10_021) {
                    Assert.False(lostReply.IsCompleted, "The child finished before Redis confirmed a mutation without acknowledgement.");
                    await Task.Delay(TimeSpan.FromMilliseconds(20), observation.Token);
                }
                Assert.False(lostReply.IsCompleted);
            }
            finally { relay.Partition(); }
            Assert.StartsWith("redis-error:", await lostReply.WaitAsync(TimeSpan.FromSeconds(15), ct));
            relay.Restore();
            Assert.Equal("ok", await faulted.ExchangeAsync("up", ct));
            Assert.Equal("unknown", await faulted.ExchangeAsync("flush", ct));
            Assert.Equal("unknown", await faulted.ExchangeAsync("value", ct));
            long committed = (await observer.GetAsync(key, ct)).Value;
            Assert.Equal(10_021, committed);

            // Other writers are at the barrier. Only then is an explicit replacement safe.
            Assert.Equal("ok", await faulted.ExchangeAsync($"reconcile {committed.ToString(CultureInfo.InvariantCulture)}", ct));
            Assert.Equal("ok", await faulted.ExchangeAsync("add 2 infinite", ct));
            Assert.Equal("ok", await faulted.ExchangeAsync("flush", ct));
            await AssertViewsAsync(nodes, "10023", ct);
            Assert.Equal(10_023, (await observer.GetAsync(key, ct)).Value);
            TimeSpan ttl = Assert.IsType<TimeSpan>(await observer.GetTtlAsync(key, ct));
            Assert.InRange(ttl, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(3));

            await Task.WhenAll(nodes.Select(node => node.FinishAsync(ct)));
        }
        finally {
            if(cleanup is { } key) await observer.DeleteAsync(key, CancellationToken.None);
        }
    }

    private static async Task AssertViewsAsync(RedisCounterChild[] nodes, string expected, CancellationToken ct) {
        Assert.All(await Task.WhenAll(nodes.Select(node => node.ExchangeAsync("refresh", ct))),
            actual => Assert.Equal(expected, actual));
    }
}
