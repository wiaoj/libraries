using Wiaoj.LoadBalancing.Internal;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Primitives;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

public sealed class ReadinessRefreshTests {
    private static readonly EndpointId First = EndpointId.From("first");
    private static readonly EndpointId Second = EndpointId.From("second");

    [Fact]
    public void EquivalentFreshUriPreservesReadinessAndWarmup() {
        Uri original = new("http://127.0.0.1:8081/");
        Uri equivalent = new(original.AbsoluteUri);
        Assert.NotSame(original, equivalent);
        AssertEquivalentRefreshPreservesWarmup(original, equivalent);
    }

    [Fact]
    public void EquivalentValueTypePreservesReadinessAndWarmup() =>
        AssertEquivalentRefreshPreservesWarmup(17, 17);

    private static void AssertEquivalentRefreshPreservesWarmup<T>(T original, T equivalent) {
        var clock = new ManualClock();
        EndpointPool<T> pool = new([new(First, original)], new EndpointPoolOptions {
            RequireActiveReadiness = true,
            TimeProvider = clock,
            SlowStart = new SlowStartOptions(TimeSpan.FromSeconds(10), Percentage.FromInt(25))
        });
        LoadBalancer<T> selector = new(pool, new RoundRobinPolicy<T>());
        using var session = pool.StartReadinessMonitor();
        session.BeginRound();
        Assert.True(session.TryBeginProbe(out var probe));
        Assert.True(session.CompleteProbe(probe, true));
        clock.Now = TimeSpan.FromSeconds(5).Ticks;
        var before = (EndpointRuntime<T>)Assert.Single(pool.Endpoints);
        var beforeSignals = before.Accounting.Signals;
        Assert.NotNull(beforeSignals);
        Assert.Equal(0.625, beforeSignals.GetSlowStartFraction(clock.Now, out long phase));

        pool.UpdateEndpoints([new(First, equivalent)]);
        Assert.True(selector.TryAcquire(default, out var fresh));
        using(fresh)
            Assert.Equal(equivalent, fresh.Endpoint);
        var after = (EndpointRuntime<T>)Assert.Single(pool.Endpoints);
        var afterSignals = after.Accounting.Signals;
        Assert.NotNull(afterSignals);
        Assert.Equal(0.625, afterSignals.GetSlowStartFraction(clock.Now, out long currentPhase));
        Assert.Equal(phase, currentPhase);
    }

    [Fact]
    public void PublicationDuringProbeDoesNotSkipSiblingOrAcceptObsoleteReplacement() {
        EndpointDefinition<string> old = new(First, "old");
        EndpointDefinition<string> current = new(First, "replacement");
        EndpointDefinition<string> sibling = new(Second, "sibling");
        EndpointPool<string> pool = new([old, sibling], new EndpointPoolOptions { RequireActiveReadiness = true });
        using var session = pool.StartReadinessMonitor();

        session.BeginRound();
        Assert.True(session.TryBeginProbe(out var retired));
        Assert.Equal("old", retired.Endpoint);
        pool.UpdateEndpoints([sibling, current]);
        Assert.False(session.CompleteProbe(retired, true));
        Assert.True(session.TryBeginProbe(out var surviving));
        Assert.Equal("sibling", surviving.Endpoint);
        pool.UpdateEndpoints([current, sibling]);
        Assert.True(session.CompleteProbe(surviving, true));
        Assert.False(session.TryBeginProbe(out _));
        var selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        Assert.True(selector.TryAcquire(default, out var lease));
        using(lease)
            Assert.Equal(Second, lease.EndpointId);

        session.BeginRound();
        Assert.True(session.TryBeginProbe(out var replacement));
        Assert.Equal("replacement", replacement.Endpoint);
        pool.UpdateEndpoints([sibling, current]);
        Assert.True(session.CompleteProbe(replacement, true));
        Assert.True(session.TryBeginProbe(out var siblingAgain));
        Assert.Equal("sibling", siblingAgain.Endpoint);
        pool.UpdateEndpoints([current, sibling]);
        Assert.True(session.CompleteProbe(siblingAgain, true));
        Assert.False(session.TryBeginProbe(out _));
    }

    private sealed class ManualClock : TimeProvider {
        public long Now { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
    }
}
