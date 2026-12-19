using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Wiaoj.ServiceDiscovery.Configuration.Tests.Unit;

public sealed class ConfiguredMembershipTests {
    [Fact]
    public void SourceOptionsProjectCanonicalStableIdentityIndependentOfInputOrder() {
        var opts = new ConfiguredServiceDiscoveryOptions {
            Endpoints = [
                new() { Host = "Z.WORKER", Port = 80 },
                new() { Host = "a.worker", Port = 81 },
                new() { Host = "a.worker", Port = 80 }
            ]
        };
        var selected = ConfiguredMembership.Create("workers", opts);
        ServiceEndpoint[] expected = [new("a.worker", 80), new("a.worker", 81), new("z.worker", 80)];
        Assert.Equal(expected, selected.ToArray());
        opts.Endpoints[0]!.Host = "other";
        Assert.Equal("z.worker", selected[2].Host);
    }

    [Theory]
    [InlineData(null, 80)]
    [InlineData("worker", null)]
    [InlineData("worker", 0)]
    [InlineData("worker", 65536)]
    [InlineData("http://worker", 80)]
    public void RejectsInvalidEndpoint(string? host, int? port) =>
        Assert.False(ConfiguredMembership.TryCreate(new() { Endpoints = [new() { Host = host, Port = port }] },
            out _, out _));

    [Fact]
    public void RejectsNullMembersAndOverLimitOptions() {
        Assert.False(ConfiguredMembership.TryCreate(new() { Endpoints = [null] }, out _, out _));
        Assert.False(ConfiguredMembership.TryCreate(new() { Endpoints = new ConfiguredServiceEndpointOptions[1025] }, out _, out _));
    }

    [Fact]
    public void DisabledStateOverridesUnusableInheritedEntries() =>
        Assert.Empty(ConfiguredMembership.Create("disabled", new() {
            Disabled = true, Endpoints = [null]
        }));

    [Fact]
    public async Task LeaseRenewsWithStableRevisionAndStopsWithCancellation() {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var source = new StaticConfiguredEndpointSource([new("worker", 8080)], clock);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await using var watch = source.WatchAsync(cancel.Token).GetAsyncEnumerator();

        Assert.True(await watch.MoveNextAsync());
        EndpointSnapshot first = watch.Current;
        Task<bool> refresh = watch.MoveNextAsync().AsTask();
        Assert.False(refresh.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(15));
        Assert.True(await refresh.WaitAsync(TimeSpan.FromSeconds(5), cancel.Token));
        Assert.Equal(first.Revision, watch.Current.Revision);
        Assert.Equal(first.ObservedAt.AddSeconds(15), watch.Current.ObservedAt);
        Assert.Equal(first.ValidUntil.AddSeconds(15), watch.Current.ValidUntil);
        Assert.Equal(first.Endpoints.ToArray(), watch.Current.Endpoints.ToArray());

        Task<bool> pending = watch.MoveNextAsync().AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
    }
}
