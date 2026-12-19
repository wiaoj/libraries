using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Wiaoj.DistributedCounter;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

public sealed class CompositeProbeRollbackTests {
    private static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(false, "deny")]
    [InlineData(false, "throw")]
    [InlineData(false, "cancel")]
    [InlineData(true, "deny")]
    [InlineData(true, "throw")]
    [InlineData(true, "cancel")]
    public async Task Later_tier_failure_leaves_early_half_open_capacity(bool sampling, string mode) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int round = 0; round < 64; round++) {
            FakeTimeProvider clock = new();
            await using ServiceProvider provider = CreateProvider(clock);
            ICircuitBreaker early = CreateBreaker(provider, clock, sampling, sampling ? 2 : 1);
            const string key = "operation";
            await Trip(early, key, ct);
            clock.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));

            using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var later = new ScriptedTier(token => mode switch {
                "deny" => ValueTask.FromResult(CircuitExecutionDecision.Denied(TimeSpan.FromSeconds(9))),
                "throw" => ValueTask.FromException<CircuitExecutionDecision>(new InvalidOperationException("Later tier fault.")),
                _ => Cancel(caller, token)
            });
            CompositeCircuitBreaker composite = new(new ResilientCircuitBreaker(early), later);

            if(mode == "deny") {
                var blocked = await composite.TryAcquireAsync(key, caller.Token);
                Assert.False(blocked.IsAllowed);
                Assert.Equal(TimeSpan.FromSeconds(9), blocked.RetryAfter);
            } else if(mode == "throw") {
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => composite.TryAcquireAsync(key, caller.Token).AsTask());
                Assert.Equal("Later tier fault.", error.Message);
            } else {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => composite.TryAcquireAsync(key, caller.Token).AsTask());
            }

            Assert.Equal(CircuitState.HalfOpen, await early.GetStateAsync(key, ct));
            Assert.Equal(CircuitState.HalfOpen, (await early.TryAcquireAsync(key, ct)).State);
            if(sampling) {
                Assert.Equal(CircuitState.HalfOpen, (await early.TryAcquireAsync(key, ct)).State);
            }
            Assert.False((await early.TryAcquireAsync(key, ct)).IsAllowed);
            Assert.Equal(CircuitState.Closed, (await early.TryAcquireAsync("other", ct)).State);
            Assert.Equal(0, later.RecordedOutcomes);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Late_rollback_does_not_reopen_a_slot_owned_by_a_newer_probe(bool sampling) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        await using ServiceProvider provider = CreateProvider(clock);
        ICircuitBreaker early = CreateBreaker(provider, clock, sampling, 1);
        const string key = "generation";
        await Trip(early, key, ct);
        clock.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));

        TimeSpan safetyTimeout = TimeSpan.FromSeconds(5);
        var pause = new TestPauseGate(safetyTimeout);
        ScriptedTier delayed = new(async token => {
            await pause.PauseAsync(token);
            return CircuitExecutionDecision.Denied(TimeSpan.FromSeconds(1));
        });
        var composite = new CompositeCircuitBreaker(new CompositeCircuitBreaker(early), delayed);
        Task<CircuitExecutionDecision> first = composite.TryAcquireAsync(key, ct).AsTask();
        Exception? testFailure = null;

        try {
            await pause.WaitUntilPausedAsync(ct);
            // A new open generation supersedes the older reservation.
            await early.OnFailureAsync(key, ct);
            clock.Advance(BreakDuration + TimeSpan.FromMilliseconds(1));
            Assert.Equal(CircuitState.HalfOpen, (await early.TryAcquireAsync(key, ct)).State);
        } catch(Exception error) {
            testFailure = error;
            throw;
        } finally {
            await pause.ResumeAndDrainAsync(first, testFailure);
        }

        Assert.False((await first).IsAllowed);
        Assert.False((await early.TryAcquireAsync(key, ct)).IsAllowed);
    }

    [Fact]
    public async Task Simultaneous_allowed_compositions_admit_only_the_configured_probe_count() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int round = 0; round < 64; round++) {
            FakeTimeProvider clock = new();
            await using ServiceProvider provider = CreateProvider(clock);
            ICircuitBreaker early = CreateBreaker(provider, clock, sampling: true, capacity: 2);
            var good = new ScriptedTier(_ => ValueTask.FromResult(CircuitExecutionDecision.Allowed()));
            var composite = new CompositeCircuitBreaker(early, good);
            const string key = "contended";
            await Trip(early, key, ct);
            clock.Advance(BreakDuration);
            TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<CircuitExecutionDecision>[] attempts = [.. Enumerable.Range(0, 12).Select(_ => Task.Run(async () => {
                await start.Task.WaitAsync(ct);
                return await composite.TryAcquireAsync(key, ct);
            }, ct))];
            start.SetResult();
            var decisions = await Task.WhenAll(attempts).WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(2, decisions.Count(decision => decision.IsAllowed && decision.State == CircuitState.HalfOpen));
            Assert.Equal(10, decisions.Count(decision => !decision.IsAllowed));
            Assert.Equal(0, good.RecordedOutcomes);
        }
    }

    private static ServiceProvider CreateProvider(TimeProvider clock) {
        ServiceCollection services = new();
        services.AddSingleton(clock);
        services.AddDistributedCounter(options => options.UseInMemory());
        return services.BuildServiceProvider();
    }

    private static ICircuitBreaker CreateBreaker(ServiceProvider provider, TimeProvider clock, bool sampling, int capacity) {
        var factory = provider.GetRequiredService<IDistributedCounterFactory>();
        return sampling
            ? new SamplingWindowCircuitBreaker(factory, new() {
                BreakDuration = BreakDuration,
                SamplingWindow = TimeSpan.FromMinutes(1),
                MinimumThroughput = 2,
                FailureRateThreshold = 0.5,
                PermittedNumberOfCallsInHalfOpenState = capacity
            }, clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<SamplingWindowCircuitBreaker>.Instance)
            : new ConsecutiveFailuresCircuitBreaker(factory, new() { BreakDuration = BreakDuration, FailureThreshold = 2 },
                clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<ConsecutiveFailuresCircuitBreaker>.Instance);
    }

    private static async Task Trip(ICircuitBreaker breaker, string key, CancellationToken ct) {
        await breaker.OnFailureAsync(key, ct);
        await breaker.OnFailureAsync(key, ct);
    }

    private static ValueTask<CircuitExecutionDecision> Cancel(CancellationTokenSource caller, CancellationToken token) {
        caller.Cancel();
        return ValueTask.FromCanceled<CircuitExecutionDecision>(token);
    }

    private sealed class ScriptedTier(Func<CancellationToken, ValueTask<CircuitExecutionDecision>> run) : ICircuitBreaker {
        public int RecordedOutcomes { get; private set; }
        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) => run(cancellationToken);
        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) => ValueTask.FromResult(CircuitState.Closed);
        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
            this.RecordedOutcomes++;
            return ValueTask.CompletedTask;
        }
        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
            this.RecordedOutcomes++;
            return ValueTask.CompletedTask;
        }
    }
}
