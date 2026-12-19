using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.ServiceDiscovery;
using Wiaoj.ServiceDiscovery.Configuration;

namespace Wiaoj.LoadBalancing.ServiceDiscovery.Tests.Unit;

public sealed class ServiceDiscoveryEndpointPoolBridgeTests {
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    private sealed class RecordingPool : IEndpointPool<string> {
        private readonly object _gate = new();
        public List<EndpointDefinition<string>[]> Updates { get; } = [];
        public TaskCompletionSource FirstUpdate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<IEndpointState<string>> Endpoints => [];
        public void UpdateEndpoints(IEnumerable<EndpointDefinition<string>> definitions) {
            EndpointDefinition<string>[] update = definitions.ToArray();
            lock(this._gate) {
                this.Updates.Add(update);
            }
            this.FirstUpdate.TrySetResult();
        }
        public bool SetEnabled(EndpointId endpointId, bool isEnabled) => false;
        public ValueTask<bool> DrainAsync(EndpointId endpointId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(false);
    }

    private static (ServiceDiscoveryEndpointPoolBridge<string> Bridge, RecordingPool Pool, FakeTimeProvider Time) Create() {
        RecordingPool pool = new();
        FakeTimeProvider time = new(Now);
        return (new ServiceDiscoveryEndpointPoolBridge<string>(pool, endpoint => $"{endpoint.Host}:{endpoint.Port}", time), pool, time);
    }

    private static EndpointSnapshot Complete(string revision, params ServiceEndpoint[] endpoints) =>
        EndpointSnapshot.Complete(revision, Now, Now.AddMinutes(1), endpoints);

    [Fact]
    public void CompleteReplacesMembershipWithStableIds() {
        var (bridge, pool, _) = Create();

        ServiceDiscoveryBridgeResult result = bridge.Apply(1,
            Complete("r1", new ServiceEndpoint("worker-a", 80), new ServiceEndpoint("worker-b", 443)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Applied, result.Outcome);
        Assert.Equal(2, result.AppliedEndpoints);
        EndpointDefinition<string>[] update = Assert.Single(pool.Updates);
        Assert.Equal(["worker-a:80", "worker-b:443"], update.Select(definition => definition.Id.Value));
        Assert.Equal(["worker-a:80", "worker-b:443"], update.Select(definition => definition.Endpoint));
    }

    [Fact]
    public void AuthoritativeEmptyClearsMembership() {
        var (bridge, pool, _) = Create();

        ServiceDiscoveryBridgeResult result = bridge.Apply(1, Complete("r-empty"));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Applied, result.Outcome);
        Assert.Equal(0, result.AppliedEndpoints);
        Assert.Empty(Assert.Single(pool.Updates));
    }

    [Fact]
    public void WithdrawalClearsThePoolAndAnOlderIncarnationCannotResurrectIt() {
        var (bridge, pool, _) = Create();
        bridge.Apply(2, Complete("r1", new ServiceEndpoint("worker", 80)));

        ServiceDiscoveryBridgeResult withdrawn = bridge.Apply(2, EndpointSnapshot.Withdrawn(Now));
        ServiceDiscoveryBridgeResult replay = bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Withdrawn, withdrawn.Outcome);
        Assert.Equal(ServiceDiscoveryBridgeOutcome.StaleIncarnation, replay.Outcome);
        Assert.Equal(2, pool.Updates.Count);
        Assert.Empty(pool.Updates[^1]);
    }

    [Fact]
    public void AReconnectAcceptsTheSameRevisionInANewIncarnation() {
        var (bridge, pool, _) = Create();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        ServiceDiscoveryBridgeResult result = bridge.Apply(2, Complete("r1", new ServiceEndpoint("worker", 80)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Applied, result.Outcome);
        Assert.Equal(2, pool.Updates.Count);
    }

    [Fact]
    public void ARepeatedRevisionIsANoOp() {
        var (bridge, pool, _) = Create();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        ServiceDiscoveryBridgeResult result = bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Duplicate, result.Outcome);
        Assert.Single(pool.Updates);
    }

    [Fact]
    public void AnExpiredObservationIsNotApplied() {
        var (bridge, pool, _) = Create();
        EndpointSnapshot expired = EndpointSnapshot.Complete("r1", Now.AddMinutes(-2), Now.AddMinutes(-1), [new ServiceEndpoint("worker", 80)]);

        ServiceDiscoveryBridgeResult result = bridge.Apply(1, expired);

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Expired, result.Outcome);
        Assert.Empty(pool.Updates);
    }

    [Fact]
    public void CancellationBeforeThePoolUpdateWritesNothing() {
        var (bridge, pool, _) = Create();
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        Assert.Throws<OperationCanceledException>(() => bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)), cancelled.Token));
        Assert.Empty(pool.Updates);
    }

    [Fact]
    public void RegistrationResolvesTheKeyedPoolAndApplies() {
        ServiceCollection services = new();
        RecordingPool pool = new();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddKeyedSingleton<IEndpointPool<string>>("payments", pool);
        services.AddLoadBalancingServiceDiscoveryBridge<string>(options => {
            options.Map = endpoint => $"{endpoint.Host}:{endpoint.Port}";
            options.PoolKey = "payments";
        });
        using ServiceProvider provider = services.BuildServiceProvider();

        ServiceDiscoveryEndpointPoolBridge<string> bridge =
            provider.GetRequiredService<ServiceDiscoveryEndpointPoolBridge<string>>();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        Assert.Single(pool.Updates);
    }

    [Fact]
    public void UnavailableClearsMembershipAndTheSameIncarnationRecovers() {
        var (bridge, pool, _) = Create();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        ServiceDiscoveryBridgeResult unavailable = bridge.MarkUnavailable(1);
        ServiceDiscoveryBridgeResult recovered = bridge.Apply(1, Complete("r2", new ServiceEndpoint("worker", 80)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Unavailable, unavailable.Outcome);
        Assert.Equal(ServiceDiscoveryBridgeOutcome.Applied, recovered.Outcome);
        Assert.Equal(3, pool.Updates.Count);
        Assert.Empty(pool.Updates[1]);
    }

    [Fact]
    public void AWithdrawalIsRecoveredByAFreshCompleteInTheSameIncarnation() {
        var (bridge, pool, _) = Create();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));
        bridge.Apply(1, EndpointSnapshot.Withdrawn(Now));

        ServiceDiscoveryBridgeResult recovered = bridge.Apply(1, Complete("r2", new ServiceEndpoint("worker", 80)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Applied, recovered.Outcome);
        Assert.Equal(3, pool.Updates.Count);
    }

    [Fact]
    public void AnExpiredReplayAfterWithdrawalCannotResurrectMembers() {
        var (bridge, pool, time) = Create();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));
        bridge.Apply(1, EndpointSnapshot.Withdrawn(Now));
        time.Advance(TimeSpan.FromMinutes(2));

        ServiceDiscoveryBridgeResult replay = bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker", 80)));

        Assert.Equal(ServiceDiscoveryBridgeOutcome.Expired, replay.Outcome);
        Assert.Equal(2, pool.Updates.Count);
    }

    [Fact]
    public async Task OverlappingBridgesNeverPublishAPartialMembership() {
        RecordingPool pool = new();
        FakeTimeProvider time = new(Now);
        var left = new ServiceDiscoveryEndpointPoolBridge<string>(pool, endpoint => $"left:{endpoint.Host}", time);
        var right = new ServiceDiscoveryEndpointPoolBridge<string>(pool, endpoint => $"right:{endpoint.Host}", time);

        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => Task.Run(() => {
            left.Apply(1, EndpointSnapshot.Complete($"l{i}", Now, Now.AddMinutes(1), [new ServiceEndpoint("left-worker", 80)]));
            right.Apply(1, EndpointSnapshot.Complete($"r{i}", Now, Now.AddMinutes(1), [new ServiceEndpoint("right-worker", 80)]));
        })));

        Assert.All(pool.Updates, update => {
            EndpointDefinition<string> single = Assert.Single(update);
            Assert.True(single.Id.Value is "left-worker:80" or "right-worker:80");
        });
    }

    [Fact]
    public void AddressReplacementIsPublishedAsOneCompleteUpdate() {
        var (bridge, pool, _) = Create();
        bridge.Apply(1, Complete("r1", new ServiceEndpoint("worker-a", 80)));

        bridge.Apply(1, Complete("r2", new ServiceEndpoint("worker-b", 80)));

        Assert.Equal(2, pool.Updates.Count);
        Assert.Equal("worker-b:80", Assert.Single(pool.Updates[^1]).Id.Value);
    }

    private sealed class FakeSource(params EndpointSnapshot[] snapshots) : IServiceEndpointSource {
        public async IAsyncEnumerable<EndpointSnapshot> WatchAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default) {
            foreach(EndpointSnapshot snapshot in snapshots) {
                cancellationToken.ThrowIfCancellationRequested();
                yield return snapshot;
                await Task.Yield();
            }
        }
    }

    [Fact]
    public async Task RunAppliesEveryObservationOfOneSubscription() {
        var (bridge, pool, _) = Create();
        FakeSource source = new(
            Complete("r1", new ServiceEndpoint("worker-a", 80)),
            Complete("r2", new ServiceEndpoint("worker-b", 80)),
            EndpointSnapshot.Withdrawn(Now));

        int changes = await bridge.RunAsync(source, incarnation: 5, TestContext.Current.CancellationToken);

        Assert.Equal(3, changes);
        Assert.Equal(3, pool.Updates.Count);
        Assert.Empty(pool.Updates[^1]);
    }

    [Fact]
    public async Task RunStopsOnCancellation() {
        var (bridge, pool, _) = Create();
        FakeSource source = new(Complete("r1", new ServiceEndpoint("worker", 80)), Complete("r2"));
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => bridge.RunAsync(source, incarnation: 1, cancelled.Token).AsTask());
        Assert.Empty(pool.Updates);
    }

    [Fact]
    public async Task HostAppliesTheSubscriptionThenStops() {
        var (bridge, pool, time) = Create();
        BlockingSource source = new(Complete("r1", new ServiceEndpoint("worker", 80)));
        ServiceDiscoveryBridgeService<string> service = new(bridge, source, time,
            NullLogger<ServiceDiscoveryBridgeService<string>>.Instance, TimeSpan.Zero);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await pool.FirstUpdate.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Single(pool.Updates);
    }

    [Fact]
    public async Task ConfiguredProviderFeedsTheBridge() {
        var (bridge, pool, time) = Create();
        ServiceCollection services = new();
        services.AddSingleton<TimeProvider>(time);
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["catalog:Endpoints:0:Host"] = "worker-a",
            ["catalog:Endpoints:0:Port"] = "8080"
        }).Build();
        services.AddConfiguredServiceDiscovery("catalog", configuration.GetSection("catalog"));
        using ServiceProvider provider = services.BuildServiceProvider();
        IServiceEndpointSource source = provider.GetRequiredKeyedService<IServiceEndpointSource>("catalog");

        using CancellationTokenSource stop = new();
        Task run = bridge.RunAsync(source, incarnation: 1, stop.Token).AsTask();
        await pool.FirstUpdate.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.Equal("worker-a:8080", Assert.Single(pool.Updates)[0].Id.Value);
    }

    private sealed class BlockingSource(EndpointSnapshot snapshot) : IServiceEndpointSource {
        public async IAsyncEnumerable<EndpointSnapshot> WatchAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default) {
            yield return snapshot;
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
}
