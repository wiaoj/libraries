using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

public sealed class ScriptedCircuitOperationTests {
    private static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(10);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Probe_contention_replays_a_paused_tier_and_leaves_no_pending_work() {
        FakeTimeProvider clock = new();
        TrackingTimeProvider time = new(clock);
        await using ServiceProvider provider = CreateProvider(time);
        ICircuitBreaker early = new ConsecutiveFailuresCircuitBreaker(
            provider.GetRequiredService<IDistributedCounterFactory>(),
            new() { BreakDuration = BreakDuration, FailureThreshold = 2 },
            time,
            NullLogger<ConsecutiveFailuresCircuitBreaker>.Instance);
        const string key = "contended";
        await early.OnFailureAsync(key, Ct);
        await early.OnFailureAsync(key, Ct);
        clock.Advance(BreakDuration);

        TestPauseGate gate = new(TimeSpan.FromSeconds(5));
        ScriptedOperation<CircuitExecutionDecision> script = new ScriptedOperation<CircuitExecutionDecision>()
            .ThenPause(gate, CircuitExecutionDecision.Allowed())
            .Then(CircuitExecutionDecision.Allowed());
        CompositeCircuitBreaker composite = new(early, new ScriptedTier(script));
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        DisposalProbe owner = DisposalProbe.Wrap(caller);
        Task<CircuitExecutionDecision> pending = composite.TryAcquireAsync(key, caller.Token).AsTask();

        try {
            await gate.WaitUntilPausedAsync(Ct);
            Assert.False(pending.IsCompleted);
            LeakAssertions.AssertNoPendingTimers(time);
        } finally {
            await gate.ResumeAndDrainAsync(pending, originalFailure: null);
            owner.Dispose();
        }

        Assert.True((await pending).IsAllowed);
        Assert.Equal(1, script.Invocations);
        LeakAssertions.AssertCompleted(pending);
        LeakAssertions.AssertDisposed(owner);
        LeakAssertions.AssertNoPendingTimers(time);
    }

    private static ServiceProvider CreateProvider(TimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton(clock);
        services.AddDistributedCounter(options => options.UseInMemory());
        return services.BuildServiceProvider();
    }

    private sealed class ScriptedTier(ScriptedOperation<CircuitExecutionDecision> script) : ICircuitBreaker {
        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) =>
            script.InvokeAsync(cancellationToken);

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CircuitState.Closed);

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
