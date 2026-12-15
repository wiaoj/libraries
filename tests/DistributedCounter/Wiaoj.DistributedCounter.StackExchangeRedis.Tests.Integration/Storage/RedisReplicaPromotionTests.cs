using System.Globalization;
using System.Net;
using DotNet.Testcontainers.Builders;
using StackExchange.Redis;
using Testcontainers.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Storage;

[Trait("Category", "Integration")]
[Trait("Component", "Redis")]
public sealed class RedisReplicaPromotionTests {
    [Fact]
    public async Task Three_workers_recover_through_a_promoted_replica_without_replaying_an_unacknowledged_write() {
        using CancellationTokenSource lifetime =
            CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        lifetime.CancelAfter(TimeSpan.FromMinutes(4));
        CancellationToken ct = lifetime.Token;

        // Never use WIAOJ_TEST_REDIS: this test stops and promotes servers it owns.
        const string primaryAlias = "counter-primary";
        await using var network = new NetworkBuilder().Build();
        await network.CreateAsync(ct);
        await using RedisContainer primary = new RedisBuilder("redis:7-alpine")
            .WithNetwork(network).WithNetworkAliases(primaryAlias).Build();
        await using RedisContainer replica = new RedisBuilder("redis:7-alpine")
            .WithNetwork(network).Build();
        await Task.WhenAll(primary.StartAsync(ct), replica.StartAsync(ct));
        Assert.Equal("OK", await RedisCliAsync(replica, ct, "REPLICAOF", primaryAlias, "6379"));
        while(!(await RedisCliAsync(replica, ct, "INFO", "replication")).Contains("master_link_status:up", StringComparison.Ordinal)) {
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }

        IPEndPoint primaryEndpoint = RedisCounterProcessWorker.LoopbackEndpoint(
            ConfigurationOptions.Parse(primary.GetConnectionString()));
        IPEndPoint replicaEndpoint = RedisCounterProcessWorker.LoopbackEndpoint(
            ConfigurationOptions.Parse(replica.GetConnectionString()));
        Assert.NotEqual(primaryEndpoint, replicaEndpoint);
        await using RedisTestRelay relay = new(primaryEndpoint);
        ConfigurationOptions workerOptions = new();
        workerOptions.EndPoints.Add(IPAddress.Loopback, relay.Port);

        await using RedisCounterChild unknown = RedisCounterChild.Start();
        await using RedisCounterChild unsent = RedisCounterChild.Start();
        await using RedisCounterChild other = RedisCounterChild.Start();
        RedisCounterChild[] workers = [unknown, unsent, other];
        string name = Guid.NewGuid().ToString("N");
        string[] readiness = await Task.WhenAll(workers.Select(worker => worker.InitializeAsync(workerOptions.ToString(), name, ct)));
        string[][] fields = readiness.Select(line => line.Split('\t')).ToArray();
        int[] pids = fields.Select(field => int.Parse(field[0], CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(workers.Select(worker => worker.Id).ToArray(), pids);
        Assert.Equal(3, pids.Distinct().Count());
        Assert.DoesNotContain(Environment.ProcessId, pids);
        string key = fields[0][1];
        Assert.All(fields, field => Assert.Equal(key, field[1]));

        string[] commands = ["work 1000 401", "work 3000 703", "work 6000 1005"];
        Assert.All(await Task.WhenAll(workers.Select((worker, i) => worker.ExchangeAsync(commands[i], ct))),
            reply => Assert.Equal("ok", reply));
        await AwaitValueAsync(replica, key, "10000", ct);
        Assert.Equal("10000", await RedisCliAsync(primary, ct, "GET", key));

        // All writers are idle except one. Observe its mutation on the replica before
        // cutting its reply channel; other workers must not issue a flush during this window.
        Assert.Equal("ok", await unknown.ExchangeAsync("add 7 ttl", ct));
        relay.SuppressReplies();
        await unknown.SendAsync("flush", ct);
        Task<string> lostReply = unknown.ReceiveAsync(ct);
        try {
            await AwaitValueAsync(replica, key, "10007", ct);
            Assert.False(lostReply.IsCompleted, "The child got a result before the replica exposed the write.");
        }
        finally { relay.Partition(); }
        Assert.StartsWith("redis-error:", await lostReply.WaitAsync(TimeSpan.FromSeconds(15), ct));

        Assert.Equal("ok", await unsent.ExchangeAsync("down", ct));
        Assert.Equal("ok", await unsent.ExchangeAsync("add 11 ttl", ct));
        Assert.Equal("redis-error:RedisConnectionException", await unsent.ExchangeAsync("flush", ct));
        Assert.Equal("10007", await RedisCliAsync(replica, ct, "GET", key));

        await primary.StopAsync(ct);
        Assert.Equal("OK", await RedisCliAsync(replica, ct, "REPLICAOF", "NO", "ONE"));
        Assert.Equal("master", (await RedisCliAsync(replica, ct, "ROLE")).Split('\n')[0].Trim());
        Assert.Equal("10007", await RedisCliAsync(replica, ct, "GET", key));
        relay.Restore(replicaEndpoint);
        Assert.All(await Task.WhenAll(workers.Select(worker => worker.ExchangeAsync("up", ct))),
            reply => Assert.Equal("ok", reply));

        // Unknown is still quarantined; the confirmed unsent work can be retried.
        Assert.Equal("unknown", await unknown.ExchangeAsync("flush", ct));
        Assert.Equal("unknown", await unknown.ExchangeAsync("value", ct));
        Assert.Equal("10007", await RedisCliAsync(replica, ct, "GET", key));
        Assert.Equal("ok", await unsent.ExchangeAsync("flush", ct));
        Assert.Equal("ok", await unsent.ExchangeAsync("flush", ct));
        Assert.Equal("10018", await RedisCliAsync(replica, ct, "GET", key));

        // Reconcile only while other writers are idle, then verify all three views
        // and a fresh post-promotion write from an unfaulted worker.
        Assert.Equal("ok", await unknown.ExchangeAsync("reconcile 10018", ct));
        Assert.Equal("ok", await other.ExchangeAsync("work 2 2", ct));
        Assert.All(await Task.WhenAll(workers.Select(worker => worker.ExchangeAsync("refresh", ct))),
            value => Assert.Equal("10020", value));
        Assert.Equal("10020", await RedisCliAsync(replica, ct, "GET", key));
        await Task.WhenAll(workers.Select(worker => worker.FinishAsync(ct)));
    }

    private static async Task AwaitValueAsync(RedisContainer server, string key, string expected, CancellationToken token) {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        CancellationToken ct = timeout.Token;
        while(await RedisCliAsync(server, ct, "GET", key) != expected) {
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
        }
    }

    private static async Task<string> RedisCliAsync(RedisContainer server, CancellationToken ct, params string[] command) {
        string[] arguments = ["redis-cli", "-e", "--raw", .. command];
        var result = await server.ExecAsync(arguments, ct);
        Assert.True(result.ExitCode == 0, result.Stderr);
        return result.Stdout.Trim();
    }
}
