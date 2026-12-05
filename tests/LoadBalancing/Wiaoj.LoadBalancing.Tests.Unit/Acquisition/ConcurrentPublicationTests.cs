using Wiaoj.LoadBalancing.Policies;
using Xunit;
using static Wiaoj.LoadBalancing.Tests.Unit.BalancerTestSupport;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class ConcurrentPublicationTests {
    [Fact]
    public async Task Replacement_IsOrderedWithOutstandingSelectionAndKeepsItsAccountingSeparate() {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        EndpointId id = Id("a");
        var pool = new EndpointPool<string>([new(id, "old")]);
        using var pause = new Pause();
        var policy = new PausingPolicy(pause, cancellation);
        var selector = new LoadBalancer<string>(pool, policy);
        var selecting = Task.Run(() => Acquire(selector), cancellation);
        var adminStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task updating;

        try {
            await pause.Entered.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            updating = Task.Run(() => {
                adminStarted.SetResult();
                pool.UpdateEndpoints([new(id, "new")]);
            }, cancellation);
            await adminStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        } finally {
            pause.Resume();
        }

        using var original = await selecting.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        await updating.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        using var current = Acquire(new LoadBalancer<string>(pool, new RoundRobinPolicy<string>()));
        Assert.Equal("old", original.Endpoint);
        Assert.Equal("new", current.Endpoint);
        Assert.Equal(1, policy.Calls);
        Assert.Equal(1, original.State.InFlight);
        Assert.Equal(1, current.State.InFlight);
        original.Dispose();
        Assert.Equal(0, original.State.InFlight);
        Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public async Task ConcurrentReservation_LeastInFlightSeesTheFirstCommittedLease() {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var pool = new EndpointPool<string>([new(Id("a"), "first"), new(Id("b"), "second")]);
        using var pause = new Pause();
        var leastPolicy = new LeastInFlightPolicy<string>();
        var least = new LoadBalancer<string>(pool, leastPolicy, new() { TimeProvider = new PausingClock(pause, cancellation) });
        var selecting = Task.Run(() => Acquire(least), cancellation);
        var otherStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ILoadBalancerLease<string>> competing;

        try {
            await pause.Entered.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            competing = Task.Run(() => {
                otherStarted.SetResult();
                return Acquire(least);
            }, cancellation);
            await otherStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        } finally {
            pause.Resume();
        }

        using var ranked = await selecting.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        using var other = await competing.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
        Assert.Equal(Id("a"), ranked.EndpointId);
        Assert.Equal(Id("b"), other.EndpointId);
        Assert.All(pool.Endpoints, candidate => Assert.Equal(1, candidate.InFlight));

        ranked.Dispose();
        other.Dispose();
        using var next = Acquire(least);
        Assert.Equal(Id("a"), next.EndpointId);
    }

    [Fact]
    public async Task DrainWaiterAndLastRelease_DoNotLoseWakeup() {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        EndpointId id = Id("a");
        var pool = new EndpointPool<string>([new(id, "first")]);
        var balancer = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());

        for(int i = 0; i < 64; i++) {
            using var held = Acquire(balancer);
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var drain = Task.Run(async () => {
                await start.Task;
                return await pool.DrainAsync(id, cancellation);
            }, cancellation);
            var release = Task.Run(async () => {
                await start.Task;
                held.Dispose();
            }, cancellation);
            start.SetResult();

            await release.WaitAsync(TimeSpan.FromSeconds(5), cancellation);
            Assert.True(await drain.WaitAsync(TimeSpan.FromSeconds(5), cancellation));
            Assert.False(balancer.TryAcquire(default, out _));
            Assert.True(pool.SetEnabled(id, true));
        }
    }

    [Fact]
    public async Task RoundRobin_ConcurrentReservationsPreserveEvenDistribution() {
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var balancer = new LoadBalancer<string>([
            new(Id("a"), "first"), new(Id("b"), "second"), new(Id("c"), "third")
        ], new RoundRobinPolicy<string>());
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = Enumerable.Range(0, 12).Select(_ => Task.Run(async () => {
            await start.Task;
            var ids = new EndpointId[60];
            for(int i = 0; i < ids.Length; i++) {
                using var lease = Acquire(balancer);
                ids[i] = lease.EndpointId;
            }
            return ids;
        }, cancellation)).ToArray();
        start.SetResult();

        var counts = (await Task.WhenAll(operations).WaitAsync(TimeSpan.FromSeconds(10), cancellation))
            .SelectMany(ids => ids).GroupBy(id => id).ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(240, counts[Id("a")]);
        Assert.Equal(240, counts[Id("b")]);
        Assert.Equal(240, counts[Id("c")]);
        Assert.All(balancer.Endpoints, entry => Assert.Equal(0, entry.InFlight));
    }

    private sealed class Pause : IDisposable {
        private readonly ManualResetEventSlim _resume = new();
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public void Block(CancellationToken cancellation) {
            _entered.TrySetResult();
            if(!_resume.Wait(TimeSpan.FromSeconds(5), cancellation))
                throw new TimeoutException("The test did not resume the paused caller.");
        }

        public void Resume() => _resume.Set();
        public void Dispose() => _resume.Dispose();
    }

    private sealed class PausingPolicy(Pause pause, CancellationToken cancellation) : ILoadBalancingPolicy<string> {
        public string Name => "Pausing";
        public int Calls { get; private set; }

        public IEndpointState<string>? Select(
            ReadOnlySpan<IEndpointState<string>> candidates,
            in LoadBalancingContext context) {
            Calls++;
            pause.Block(cancellation);
            return candidates[0];
        }
    }

    private sealed class PausingClock(Pause pause, CancellationToken cancellation) : TimeProvider {
        private int _calls;

        public override long GetTimestamp() {
            if(Interlocked.Increment(ref _calls) == 1)
                pause.Block(cancellation);
            return TimeProvider.System.GetTimestamp();
        }
    }
}
