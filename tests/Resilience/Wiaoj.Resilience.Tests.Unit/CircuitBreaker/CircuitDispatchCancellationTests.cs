using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using System.Diagnostics;
using Wiaoj.Resilience.Diagnostics;
using Wiaoj.Resilience.Tests.Unit.Diagnostics;
using Wiaoj.DistributedCounter;
using Xunit;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

[Collection(ResilienceTracingCollection.Name)]
[Trait("Category", "Unit")]
[Trait("Feature", "Resilience")]
[Trait("Component", "CircuitBreaker")]
public sealed class CircuitDispatchCancellationTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingAfterProbeReservationPreventsDispatchAndReturnsTheUnusedSlot(bool returnsValue) {
        FakeTimeProvider clock = new();
        OnProbeLogger logger = new();
        using ServiceProvider host = BuildHost(clock, logger);
        ICircuitBreaker breaker = host.GetRequiredService<ICircuitBreakerFactory>().Create("dispatch-test");
        CancellationToken testToken = TestContext.Current.CancellationToken;

        // Exercise the exact boundary with a real one-slot half-open breaker, without sleeps or a scheduler race.
        for(int iteration = 0; iteration < 50; iteration++) {
            string key = $"unused-probe-{iteration}";
            await ReachHalfOpen(breaker, key, clock, testToken);
            using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
            logger.OnNextProbe = caller.Cancel;
            int dispatches = 0;
            Task execution = returnsValue
                ? breaker.ExecuteAsync(key, _ => ValueTask.FromResult(++dispatches), caller.Token).AsTask()
                : breaker.ExecuteAsync(key, _ => {
                    dispatches++;
                    return ValueTask.CompletedTask;
                }, caller.Token).AsTask();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
            Assert.Equal(0, dispatches);
            Assert.Equal(CircuitState.HalfOpen, await breaker.GetStateAsync(key, testToken));
            CircuitExecutionDecision next = await breaker.TryAcquireAsync(key, testToken);
            Assert.True(next.IsAllowed);
            Assert.Equal(CircuitState.HalfOpen, next.State);
        }
    }

    [Fact]
    public async Task CancellingTheCallerDoesNotReturnAProbeWhileItsDispatchedOperationIsStillRunning() {
        FakeTimeProvider clock = new();
        using ServiceProvider host = BuildHost(clock, new());
        ICircuitBreaker breaker = host.GetRequiredService<ICircuitBreakerFactory>().Create("dispatch-test");
        CancellationToken testToken = TestContext.Current.CancellationToken;
        const string key = "dispatched-probe";
        await ReachHalfOpen(breaker, key, clock, testToken);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<int> execution = breaker.ExecuteAsync(key, async token => {
            entered.SetResult();
            await finish.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return 42;
        }, caller.Token).AsTask();

        Exception? primary = null;
        try {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
            caller.Cancel();
            Assert.False(execution.IsCompleted);
            Assert.False((await breaker.TryAcquireAsync(key, testToken)).IsAllowed);
        } catch(Exception error) {
            primary = error;
            throw;
        } finally {
            finish.TrySetResult();
            try {
                // A fresh bounded drain is intentional: the test/caller may already have cancelled.
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    execution.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None));
            } catch(Exception cleanup) when(primary is not null) {
                primary.Data["CircuitDispatchCleanup"] = cleanup;
            }
        }
    }

    [Fact]
    public async Task CancellationRemainsPrimaryIfUnusedProbeReleaseAndItsLoggerBothThrow() {
        CancellationToken testToken = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(testToken);
        ThrowingCleanupProbe probe = new();
        ThrowingReleaseLogger logger = new();
        ICircuitBreaker breaker = new CancelledAdmissionBreaker(caller, probe, logger);
        int dispatches = 0;

        OperationCanceledException cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            breaker.ExecuteAsync("cleanup-fault", _ => ValueTask.FromResult(++dispatches), caller.Token).AsTask());

        Assert.Equal(caller.Token, cancelled.CancellationToken);
        Assert.Equal(0, dispatches);
        Assert.Equal(1, probe.ReleaseAttempts);
        Assert.Equal(1, logger.LogAttempts);
    }

    [Fact]
    public async Task CancellationRemainsPrimaryAndRestoresParentWhenCircuitActivityStopThrows() {
        using Activity parent = new Activity("cancelled-probe-test-parent").SetIdFormat(ActivityIdFormat.W3C).Start();
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ThrowingCleanupProbe probe = new();
        ThrowingReleaseLogger logger = new();
        ICircuitBreaker breaker = new CancelledAdmissionBreaker(caller, probe, logger);
        Activity? stopped = null;
        int stops = 0;
        using ActivityListener listener = new() {
            ShouldListenTo = source => source.Name == ResilienceTracing.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                options.Name == ResilienceTracing.ExecuteActivityName && options.Parent.TraceId == parent.TraceId
                    ? ActivitySamplingResult.AllDataAndRecorded
                    : ActivitySamplingResult.None,
            ActivityStopped = activity => {
                if(activity.OperationName == ResilienceTracing.ExecuteActivityName && activity.TraceId == parent.TraceId) {
                    stopped = activity;
                    stops++;
                    throw new InvalidOperationException("circuit stop observer failed");
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        bool restoredInExecution = false;
        EventHandler<ActivityChangedEventArgs> observeRestore = (_, change) => {
            if(stopped is not null && ReferenceEquals(change.Previous, stopped) && ReferenceEquals(change.Current, parent)) {
                restoredInExecution = true;
            }
        };

        Activity.CurrentChanged += observeRestore;
        try {
            int dispatches = 0;
            OperationCanceledException cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                breaker.ExecuteAsync("stop-fault", _ => ValueTask.FromResult(++dispatches), caller.Token).AsTask());

            Assert.Equal(caller.Token, cancelled.CancellationToken);
            Assert.Equal(0, dispatches);
            Assert.Equal(1, stops);
            Assert.Same(parent, Activity.Current);
            Assert.True(restoredInExecution);
        } finally {
            Activity.CurrentChanged -= observeRestore;
        }
    }

    private sealed class CancelledAdmissionBreaker(
        CancellationTokenSource caller, IProbeReservation reservation, ILogger logger) : ICircuitBreaker, IRevertibleCircuitAdmission {
        public ValueTask<CircuitProbeAdmission> AcquireForCompositionAsync(string key, CancellationToken cancellationToken) {
            caller.Cancel();
            return ValueTask.FromResult(new CircuitProbeAdmission(CircuitExecutionDecision.HalfOpenProbe(), reservation, logger));
        }

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The test must acquire through the reversible path.");

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class ThrowingCleanupProbe : IProbeReservation {
        public int ReleaseAttempts { get; private set; }

        public ValueTask ReleaseAsync() {
            this.ReleaseAttempts++;
            return ValueTask.FromException(new IOException("rollback unavailable"));
        }
    }

    private sealed class ThrowingReleaseLogger : ILogger {
        public int LogAttempts { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            this.LogAttempts++;
            throw new InvalidOperationException("log observer failed");
        }
    }

    private static ServiceProvider BuildHost(FakeTimeProvider clock, OnProbeLogger logger) {
        ServiceCollection services = new();
        services.AddSingleton<ILogger<ConsecutiveFailuresCircuitBreaker>>(logger);
        services.AddSingleton<TimeProvider>(clock);
        services.AddDistributedCounter(counter => counter.UseInMemory());
        services.AddWiaojResilience(resilience => resilience.AddConsecutiveBreaker("dispatch-test", options => {
            options.FailureThreshold = 2;
            options.BreakDuration = TimeSpan.FromMinutes(1);
        }));
        return services.BuildServiceProvider();
    }

    private static async Task ReachHalfOpen(ICircuitBreaker breaker, string key, FakeTimeProvider clock, CancellationToken ct) {
        await breaker.OnFailureAsync(key, ct);
        await breaker.OnFailureAsync(key, ct);
        Assert.Equal(CircuitState.Open, await breaker.GetStateAsync(key, ct));
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(CircuitState.HalfOpen, await breaker.GetStateAsync(key, ct));
    }

    private sealed class OnProbeLogger : ILogger<ConsecutiveFailuresCircuitBreaker> {
        public Action? OnNextProbe { get; set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) {
            if(eventId.Name == "LogProbePermitted") {
                Action? callback = this.OnNextProbe;
                this.OnNextProbe = null;
                callback?.Invoke();
            }
        }
    }
}
