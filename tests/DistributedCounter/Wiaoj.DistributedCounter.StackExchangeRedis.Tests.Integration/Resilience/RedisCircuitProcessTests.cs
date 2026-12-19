using System.Globalization;
using StackExchange.Redis;
using Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Fixtures;

namespace Wiaoj.DistributedCounter.StackExchangeRedis.Tests.Integration.Resilience;

[Collection(RedisTestCollection.Name)]
public sealed class RedisCircuitProcessTests(RedisTestFixture fixture) {
    [Fact]
    public async Task Independent_processes_share_probe_capacity_and_recover_after_composite_denial() {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        CancellationToken ct = timeout.Token;
        await using RedisCounterChild first = RedisCounterChild.Start<RedisCircuitProcessWorker>();
        await using RedisCounterChild second = RedisCounterChild.Start<RedisCircuitProcessWorker>();
        string prefix = $"circuit-process-test:{Guid.NewGuid():N}:";
        string[] ready = await Task.WhenAll(
            first.InitializeAsync(fixture.ConnectionString, prefix, ct),
            second.InitializeAsync(fixture.ConnectionString, prefix, ct));
        Assert.Equal(first.Id.ToString(CultureInfo.InvariantCulture), ready[0]);
        Assert.Equal(second.Id.ToString(CultureInfo.InvariantCulture), ready[1]);
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotEqual(Environment.ProcessId, first.Id);
        Assert.NotEqual(Environment.ProcessId, second.Id);
        Assert.InRange(Assert.Single(fixture.Connection.GetServers()).Version, new Version(7, 0), new Version(7, int.MaxValue));

        for(int round = 0; round < 50; round++) {
            string key = "target-" + round.ToString(CultureInfo.InvariantCulture);
            RedisCounterChild opener = round % 2 == 0 ? first : second;
            RedisCounterChild peer = round % 2 == 0 ? second : first;
            Assert.Equal("Closed", await opener.ExchangeAsync($"acquire {key}", ct));
            Assert.Equal("ok", await opener.ExchangeAsync($"trip {key}", ct));
            Assert.Equal("Denied", await peer.ExchangeAsync($"acquire {key}", ct));
            Assert.Equal("Closed", await peer.ExchangeAsync("acquire unrelated-control", ct));

            // Move both application clocks together, without waiting for physical Redis expiry.
            // Arm the contenders first; neither records success until both admissions are observed.
            Assert.Equal(new[] { "ok", "ok" }, await Task.WhenAll(
                first.ExchangeAsync("advance", ct), second.ExchangeAsync("advance", ct)));
            Assert.Equal("RolledBack", await opener.ExchangeAsync($"composite {key}", ct));
            Assert.Equal(new[] { "armed", "armed" }, await Task.WhenAll(
                first.ExchangeAsync($"arm {key}", ct), second.ExchangeAsync($"arm {key}", ct)));
            string[] results = await Task.WhenAll(first.ExchangeAsync("go", ct), second.ExchangeAsync("go", ct));
            int winner = Array.IndexOf(results, "HalfOpen");
            Assert.InRange(winner, 0, 1);
            Assert.Equal("Denied", results[1 - winner]);

            RedisCounterChild admitted = winner == 0 ? first : second;
            RedisCounterChild denied = winner == 0 ? second : first;
            Assert.Equal("ok", await admitted.ExchangeAsync($"success {key}", ct));
            Assert.Equal("Closed", await denied.ExchangeAsync($"acquire {key}", ct));
        }

        await Task.WhenAll(first.FinishAsync(ct), second.FinishAsync(ct));
    }
}
