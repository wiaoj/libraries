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
}
