using System.Globalization;
using System.Net;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Resilience;

[Collection(RedisTestCollection.Name)]
public sealed class RedisRetryBudgetProcessTests(RedisTestFixture fixture) {
    [Fact]
    public async Task Two_processes_share_extra_attempts_and_confirm_admission_again_after_link_reconnect() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        ConfigurationOptions relayOptions = ConfigurationOptions.Parse(fixture.ConnectionString);
        await using RedisTestRelay relay = new(RedisCounterProcessWorker.LoopbackEndpoint(relayOptions));
        relayOptions.EndPoints.Clear();
        relayOptions.EndPoints.Add(IPAddress.Loopback, relay.Port);
        await using RedisCounterChild faulted = RedisCounterChild.Start<RedisRetryBudgetProcessWorker>();
        await using RedisCounterChild peer = RedisCounterChild.Start<RedisRetryBudgetProcessWorker>();
        string prefix = $"retry-budget-process-test:{Guid.NewGuid():N}:";
        string[] ready = await Task.WhenAll(
            faulted.InitializeAsync(relayOptions.ToString(includePassword: true), prefix, ct),
            peer.InitializeAsync(fixture.ConnectionString, prefix, ct));
        Assert.Equal(faulted.Id.ToString(CultureInfo.InvariantCulture), ready[0]);
        Assert.Equal(peer.Id.ToString(CultureInfo.InvariantCulture), ready[1]);
        Assert.NotEqual(faulted.Id, peer.Id);

        // A first attempt is never charged. Exactly one extra attempt may execute
        // per scope, even when both independent callers reach admission together.
        for(int round = 0; round < 50; round++) {
            string key = "contested-" + round.ToString(CultureInfo.InvariantCulture);
            Assert.Equal(new[] { "armed", "armed" }, await Task.WhenAll(
                faulted.ExchangeAsync($"arm {key}", ct), peer.ExchangeAsync($"arm {key}", ct)));
            string[] results = await Task.WhenAll(faulted.ExchangeAsync("go", ct), peer.ExchangeAsync("go", ct));
            Assert.Equal(new[] { "1:503", "2:200" }, results.Order(StringComparer.Ordinal).ToArray());
        }
        Assert.Equal("2:200", await peer.ExchangeAsync("run unrelated-control", ct));

        const string recoveryScope = "recovery";
        relay.Partition();
        Assert.Equal("ok", await faulted.ExchangeAsync("down", ct));
        Assert.Equal("1:503", await faulted.ExchangeAsync($"run {recoveryScope}", ct));
        Assert.Equal("ok", await peer.ExchangeAsync("up", ct));
        relay.Restore();
        Assert.Equal("ok", await faulted.ExchangeAsync("up", ct));
        Assert.Equal("2:200", await faulted.ExchangeAsync($"run {recoveryScope}", ct));
        Assert.Equal("1:503", await peer.ExchangeAsync($"run {recoveryScope}", ct));

        await Task.WhenAll(faulted.FinishAsync(ct), peer.FinishAsync(ct));
    }

    [Fact]
    public async Task Lost_redis_reply_does_not_authorize_retry_even_when_the_debit_committed() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        ConfigurationOptions relayOptions = ConfigurationOptions.Parse(fixture.ConnectionString);
        // Keep the sender waiting while the observer proves the commit. The peer and
        // the existing disconnect test still use their original command timeouts.
        relayOptions.AsyncTimeout = 45_000;
        await using RedisTestRelay relay = new(RedisCounterProcessWorker.LoopbackEndpoint(relayOptions));
        relayOptions.EndPoints.Clear();
        relayOptions.EndPoints.Add(IPAddress.Loopback, relay.Port);
        await using RedisCounterChild faulted = RedisCounterChild.Start<RedisRetryBudgetProcessWorker>();
        await using RedisCounterChild peer = RedisCounterChild.Start<RedisRetryBudgetProcessWorker>();
        string prefix = $"retry-budget-lost-reply:{Guid.NewGuid():N}:";
        const string scope = "ambiguous";
        const string controlScope = "unrelated";
        const string warmupScope = "script-warmup";
        RedisKey physicalKey = prefix + scope;
        RedisKey controlKey = prefix + controlScope;
        IDatabase observer = fixture.Connection.GetDatabase();
        Exception? testFailure = null;

        try {
            string[] ready = await Task.WhenAll(
                faulted.InitializeAsync(relayOptions.ToString(includePassword: true), prefix, ct),
                peer.InitializeAsync(fixture.ConnectionString, prefix, ct));
            Assert.Equal(faulted.Id.ToString(CultureInfo.InvariantCulture), ready[0]);
            Assert.Equal(peer.Id.ToString(CultureInfo.InvariantCulture), ready[1]);
            Assert.NotEqual(faulted.Id, peer.Id);
            Assert.NotEqual(Environment.ProcessId, faulted.Id);
            Assert.NotEqual(Environment.ProcessId, peer.Id);
            // Complete a real admission on this connection to prime Redis script state
            // before hiding replies. The warmup never spends from the candidate scope.
            Assert.Equal("2:200", await faulted.ExchangeAsync($"run {warmupScope}", ct));
            Assert.False(await observer.KeyExistsAsync(physicalKey));

            relay.SuppressReplies();
            await faulted.SendAsync($"run {scope}", ct);
            Task<string> pending = faulted.ReceiveAsync(ct);
            Exception? observationFailure = null;
            try {
                using var observation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                observation.CancelAfter(TimeSpan.FromSeconds(15));
                while(true) {
                    RedisValue recorded = await observer.StringGetAsync(physicalKey).WaitAsync(observation.Token);
                    Assert.False(pending.IsCompleted, "The sender completed before the committed debit was observed.");
                    if(!recorded.IsNull) {
                        Assert.Equal(1L, (long)recorded);
                        break;
                    }

                    await Task.Delay(TimeSpan.FromMilliseconds(20), observation.Token);
                }
            } catch(Exception error) {
                observationFailure = error;
                throw;
            } finally {
                relay.Partition();
                try {
                    await pending.WaitAsync(TimeSpan.FromSeconds(15));
                } catch(Exception drainFailure) when(observationFailure is not null) {
                    observationFailure.Data["RedisBudgetObservationCleanupFailure"] = drainFailure;
                }
            }

            Assert.Equal("1:503", await pending);
            Assert.Equal("1:503", await peer.ExchangeAsync($"run {scope}", ct));
            Assert.Equal("2:200", await peer.ExchangeAsync($"run {controlScope}", ct));

            relay.Restore();
            Assert.Equal("ok", await faulted.ExchangeAsync("up", ct));
            Assert.Equal("1:503", await faulted.ExchangeAsync($"run {scope}", ct));
            Assert.Equal(1L, (long)await observer.StringGetAsync(physicalKey));
            TimeSpan ttl = Assert.IsType<TimeSpan>(await observer.KeyTimeToLiveAsync(physicalKey));
            Assert.InRange(ttl, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(2));
            await Task.WhenAll(faulted.FinishAsync(ct), peer.FinishAsync(ct));
        } catch(Exception error) {
            testFailure = error;
            throw;
        } finally {
            try {
                RedisKey[] cleanupKeys = [physicalKey, controlKey, prefix + warmupScope];
                await observer.KeyDeleteAsync(cleanupKeys).WaitAsync(TimeSpan.FromSeconds(5));
            } catch(Exception cleanupFailure) when(testFailure is not null) {
                testFailure.Data["RedisBudgetKeyCleanupFailure"] = cleanupFailure;
            }
        }
    }
}
