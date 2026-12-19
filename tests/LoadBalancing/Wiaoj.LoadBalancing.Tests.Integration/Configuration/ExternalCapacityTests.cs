using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class ExternalCapacityTests {
    private static readonly EndpointId Primary = EndpointId.From("primary");
    private static readonly EndpointId Secondary = EndpointId.From("secondary");
    private static readonly LoadBalancingPoolId PoolId = new("payments");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ProtectedKeyCannotBypassCapacityThroughAnotherSynchronousSelector() {
        var services = new ServiceCollection();
        services.AddLoadBalancing(lb => {
            lb.AddKeyedPool<Uri>("protected", pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(Primary, new Uri("https://primary.example"));
            });
            lb.AddKeyedPool<Uri>("ordinary", pool => pool.AddEndpoint(Primary, new Uri("https://ordinary.example")));
        });
        using var provider = services.BuildServiceProvider();
        var guarded = provider.GetRequiredKeyedService<EndpointPool<Uri>>("protected");
        var ordinary = provider.GetRequiredKeyedService<EndpointPool<Uri>>("ordinary");
        var registered = provider.GetRequiredKeyedService<ILoadBalancerDiagnostics<Uri>>("protected");
        Assert.False(registered.TryAcquire(default, out _, out var refusal));
        Assert.Equal(LoadBalancingDecisionReason.ExternalCapacityRequired, refusal.Reason);
        Assert.False(new LoadBalancer<Uri>(guarded, new RoundRobinPolicy<Uri>()).TryAcquire(default, out _));
        Assert.Equal(0, Assert.Single(guarded.Endpoints).InFlight);
        int providerCalls = 0;
        var capacity = new CapacityAuthority((_, _) => {
            Interlocked.Increment(ref providerCalls);
            return ValueTask.FromResult(LoadBalancingCapacityResult.Granted(new Permit()));
        });
        Assert.Throws<ArgumentException>(() => Create(ordinary, capacity));

        var result = await Create(guarded, capacity).AcquireAsync(default, new("registered"), Cancellation);
        await using var lease = GetLease(result);
        Assert.Equal("primary.example", lease.Endpoint.Host);
        Assert.Equal(1, providerCalls);
        var independent = provider.GetRequiredKeyedService<ILoadBalancer<Uri>>("ordinary");
        Assert.True(independent.TryAcquire(default, out var ordinaryLease));
        using(ordinaryLease)
            Assert.Equal("ordinary.example", ordinaryLease!.Endpoint.Host);
        Assert.Equal(1, providerCalls);
        Assert.Equal(0, Assert.Single(ordinary.Endpoints).InFlight);
    }

    [Fact]
    public async Task AGrantReturnedAfterCancellationIsNotTransferredAndReleasesLocalCapacity() {
        var pool = CreatePool(new EndpointDefinition<Uri>(Primary, new("https://primary.example")));
        var pending = new PendingAuthority();
        var selector = Create(pool, pending);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var admission = selector.AcquireAsync(default, new("canceled"), cancel.Token).AsTask();
        var request = await pending.Entered.Task.WaitAsync(Cancellation);
        Assert.Equal(PoolId, request.PoolId);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
        var second = await selector.AcquireAsync(default, new("second"), Cancellation);
        Assert.Equal(EndpointLeaseRejectionReason.Busy, Assert.IsType<EndpointLeaseRejected>(second.Value).Reason);

        await cancel.CancelAsync();
        Assert.False(admission.IsCompleted);
        var permit = new Permit();
        pending.Response.SetResult(LoadBalancingCapacityResult.Granted(permit));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => admission);
        Assert.Equal(1, permit.Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedReleaseOfAnUntransferredGrantPreservesThePrimaryOutcome(bool cancel) {
        using var telemetry = new MeterListener();
        AsyncLocal<bool> observe = new() { Value = true };
        long reported = 0;
        int tagCount = 0;
        string? phase = null;
        telemetry.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == "Wiaoj.LoadBalancing" &&
                instrument.Name == "wiaoj.load_balancing.capacity.cleanup_failures")
                listener.EnableMeasurementEvents(instrument);
        };
        telemetry.SetMeasurementEventCallback<long>((_, measurement, tags, _) => {
            if(!observe.Value)
                return;
            Interlocked.Add(ref reported, measurement);
            tagCount = tags.Length;
            foreach(var tag in tags)
                if(tag.Key == "phase")
                    phase = tag.Value as string;
        });
        telemetry.Start();

        var pool = CreatePool(new EndpointDefinition<Uri>(Primary, new("https://primary.example")));
        var pending = new PendingAuthority();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var admission = Create(pool, pending).AcquireAsync(default, new("late-release"), cancellation.Token).AsTask();
        await pending.Entered.Task.WaitAsync(Cancellation);
        if(cancel) {
            await cancellation.CancelAsync();
        } else {
            Assert.True(pool.SetEnabled(Primary, false));
            Assert.True(pool.SetEnabled(Primary, true));
        }
        var permit = new Permit(new InvalidOperationException("Provider release failed."));
        pending.Response.SetResult(LoadBalancingCapacityResult.Granted(permit));

        if(cancel) {
            var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => admission);
            Assert.Equal(cancellation.Token, failure.CancellationToken);
        } else {
            var denial = await admission;
            Assert.Equal(EndpointLeaseRejectionReason.Unavailable, Assert.IsType<EndpointLeaseRejected>(denial.Value).Reason);
        }
        Assert.Equal(1, permit.Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(1, reported);
        Assert.Equal(1, tagCount);
        Assert.Equal("untransferred", phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ChangesWhileAuthorityIsPendingInvalidateTheOldGrantWithoutHoldingThePoolLock(bool replace) {
        var address = new Uri("https://same.example");
        var pool = CreatePool(new EndpointDefinition<Uri>(Primary, address));
        var pending = new PendingAuthority();
        var call = Create(pool, pending).AcquireAsync(default, new("old-generation"), Cancellation).AsTask();
        await pending.Entered.Task.WaitAsync(Cancellation);

        // Must complete before the provider is allowed to finish. In the replacement case,
        // the address and ID are reused but registration ownership is not.
        await Task.Run(() => {
            if(replace) {
                pool.UpdateEndpoints([]);
                pool.UpdateEndpoints([new(Primary, address)]);
            } else {
                Assert.True(pool.SetEnabled(Primary, false));
                Assert.True(pool.SetEnabled(Primary, true));
            }
        }, Cancellation).WaitAsync(Cancellation);

        var stale = new Permit();
        pending.Response.SetResult(LoadBalancingCapacityResult.Granted(stale));
        var refusal = await call;
        Assert.Equal(EndpointLeaseRejectionReason.Unavailable, Assert.IsType<EndpointLeaseRejected>(refusal.Value).Reason);
        Assert.Equal(1, stale.Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);

        var fresh = new Permit();
        var next = await Create(pool, new CapacityAuthority((_, _) =>
            ValueTask.FromResult(LoadBalancingCapacityResult.Granted(fresh)))).AcquireAsync(default, new("current"), Cancellation);
        await using var granted = GetLease(next);
        Assert.Equal(address, granted.Endpoint);
        Assert.Equal(0, fresh.Releases);
    }

    [Theory]
    [InlineData("endpoint", null, 2)]
    [InlineData("all-endpoints", EndpointLeaseRejectionReason.Busy, 2)]
    [InlineData("pool", EndpointLeaseRejectionReason.Busy, 1)]
    [InlineData("unavailable", EndpointLeaseRejectionReason.Unavailable, 1)]
    public async Task OnlyEndpointBusyAllowsBoundedReselection(
        string response, EndpointLeaseRejectionReason? expectedRejection, int expectedRequests) {
        var pool = CreatePool(new EndpointDefinition<Uri>(Primary, new("https://primary.example")),
            new EndpointDefinition<Uri>(Secondary, new("https://secondary.example")));
        var calls = new List<LoadBalancingCapacityRequest>();
        var permit = new Permit();
        var provider = new CapacityAuthority((request, _) => {
            calls.Add(request);
            var outcome = response switch {
                "endpoint" => request.EndpointId == Primary ? LoadBalancingCapacityResult.EndpointBusy :
                    LoadBalancingCapacityResult.Granted(permit),
                "all-endpoints" => LoadBalancingCapacityResult.EndpointBusy,
                "pool" => LoadBalancingCapacityResult.PoolBusy,
                _ => LoadBalancingCapacityResult.Unavailable
            };
            return ValueTask.FromResult(outcome);
        });
        LoadBalancingAttemptId attempt = new("operation");
        var result = await Create(pool, provider).AcquireAsync(default, attempt, Cancellation);
        Assert.Equal(expectedRequests, calls.Count);
        Assert.Equal(expectedRequests, calls.Select(request => request.EndpointId).Distinct().Count());
        Assert.All(calls, request => {
            Assert.Equal(PoolId, request.PoolId);
            Assert.Equal(attempt, request.AttemptId);
        });
        if(expectedRejection is { } rejection) {
            Assert.Equal(rejection, Assert.IsType<EndpointLeaseRejected>(result.Value).Reason);
        } else {
            var lease = GetLease(result);
            Assert.Equal(Secondary, lease.EndpointId);
            Assert.Equal(0, pool.Endpoints[0].InFlight);
            await lease.DisposeAsync();
            Assert.Equal(1, permit.Releases);
        }
        Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
    }

    [Fact]
    public async Task ProviderAndReleaseExceptionsDoNotStrandLocalCapacityOrDoubleRelease() {
        var pool = CreatePool(new EndpointDefinition<Uri>(Primary, new("https://primary.example")));
        var throwingProvider = Create(pool, new CapacityAuthority((_, _) => throw new InvalidOperationException("provider")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            throwingProvider.AcquireAsync(default, new("provider-error"), Cancellation).AsTask());
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);

        var permit = new Permit(new InvalidOperationException("remote release failed"));
        var granted = await Create(pool, new CapacityAuthority((_, _) =>
            ValueTask.FromResult(LoadBalancingCapacityResult.Granted(permit)))).AcquireAsync(default, new("release-error"), Cancellation);
        var lease = GetLease(granted);
        var first = lease.DisposeAsync().AsTask();
        var second = lease.DisposeAsync().AsTask();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);
        Assert.Equal(1, permit.Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    private static EndpointPool<Uri> CreatePool(params EndpointDefinition<Uri>[] definitions) =>
        new(definitions, new EndpointPoolOptions { RequireExternalCapacity = true, MaxInFlight = 1 });

    private static AsyncLoadBalancer<Uri> Create(EndpointPool<Uri> pool, ILoadBalancingCapacityProvider provider) =>
        new(pool, new RoundRobinPolicy<Uri>(), PoolId, provider);

    private static IAsyncLoadBalancerLease<Uri> GetLease(EndpointLeaseResult<Uri> result) =>
        Assert.IsType<EndpointLeaseGranted<Uri>>(result.Value).Lease;

    private sealed class PendingAuthority : ILoadBalancingCapacityProvider {
        public TaskCompletionSource<LoadBalancingCapacityRequest> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<LoadBalancingCapacityResult> Response { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) {
            // Deliberately ignores cancellation to prove ownership of a late provider grant.
            Entered.SetResult(request);
            return new(Response.Task);
        }
    }

    private sealed class CapacityAuthority(Func<LoadBalancingCapacityRequest, CancellationToken, ValueTask<LoadBalancingCapacityResult>> reserve)
        : ILoadBalancingCapacityProvider {
        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) => reserve(request, cancellationToken);
    }

    private sealed class Permit(Exception? releaseFailure = null) : IAsyncDisposable {
        public int Releases { get; private set; }
        public ValueTask DisposeAsync() {
            Releases++;
            return releaseFailure is null ? ValueTask.CompletedTask : ValueTask.FromException(releaseFailure);
        }
    }
}
