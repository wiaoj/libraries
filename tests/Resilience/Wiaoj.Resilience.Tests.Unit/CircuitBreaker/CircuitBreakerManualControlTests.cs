using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

public sealed class CircuitBreakerManualControlTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Isolate_denies_admission_and_resume_restores_it() {
        FakeTimeProvider clock = new();
        CircuitBreakerManualControl manualControl = new(clock);
        CountingBreaker inner = new();
        ManuallyControlledCircuitBreaker breaker = new(inner, manualControl, "catalog");

        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        CircuitControlResult isolated = await manualControl.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        Assert.Equal(CircuitControlOutcome.Applied, isolated.Outcome);
        Assert.True(isolated.IsIsolated);

        CircuitExecutionDecision denied = await breaker.TryAcquireAsync("read", Ct);
        Assert.False(denied.IsAllowed);
        Assert.Equal(CircuitState.Open, await breaker.GetStateAsync("read", Ct));
        int runs = 0;
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() =>
            breaker.ExecuteAsync("read", _ => {
                runs++;
                return ValueTask.FromResult(1);
            }, Ct).AsTask());
        Assert.Equal(0, runs);
        Assert.Equal(1, inner.Acquisitions);

        CircuitControlResult resume = await manualControl.ResumeAsync(new("catalog", isolated.Version, "Resume-1"), Ct);
        Assert.Equal(CircuitControlOutcome.Applied, resume.Outcome);
        Assert.False(resume.IsIsolated);
        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(CircuitState.Closed, await breaker.GetStateAsync("read", Ct));
        Assert.Equal(2, inner.Acquisitions);
    }

    [Fact]
    public async Task A_stale_callback_from_before_isolate_and_resume_cannot_change_circuit_state() {
        FakeTimeProvider clock = new();
        CircuitBreakerManualControl manualControl = new(clock);
        CountingBreaker inner = new();
        ManuallyControlledCircuitBreaker breaker = new(inner, manualControl, "catalog");
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task pending = breaker.ExecuteAsync("read", async _ => {
            entered.TrySetResult();
            await release.Task;
            throw new InvalidOperationException("late failure");
        }, Ct).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(0, inner.Failures);

        CircuitControlResult isolated = await manualControl.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        CircuitControlResult resume = await manualControl.ResumeAsync(new("catalog", isolated.Version, "Resume-1"), Ct);
        release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Equal(0, inner.Failures);
        Assert.Equal(1, inner.Acquisitions);
        Assert.Contains(manualControl.GetAudit("catalog"), entry =>
            entry.Action == CircuitControlAction.FencedOutcome
            && entry.Outcome == CircuitControlOutcome.Fenced
            && entry.ExpectedVersion == 0
            && entry.Version == resume.Version);
    }

    [Fact]
    public async Task A_duplicate_command_returns_its_original_outcome_and_a_stale_command_changes_nothing() {
        FakeTimeProvider clock = new();
        CircuitBreakerManualControl manualControl = new(clock);

        CircuitControlResult first = await manualControl.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        CircuitControlResult duplicate = await manualControl.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        CircuitControlResult staleResume = await manualControl.ResumeAsync(new("catalog", 0, "Resume-stale"), Ct);

        Assert.Equal(CircuitControlOutcome.Applied, first.Outcome);
        Assert.Equal(CircuitControlOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(first.Version, duplicate.Version);
        Assert.True(duplicate.IsIsolated);
        Assert.Equal(CircuitControlOutcome.StaleVersion, staleResume.Outcome);
        CircuitControlSnapshot snapshot = manualControl.GetSnapshot("catalog");
        Assert.True(snapshot.IsIsolated);
        Assert.Equal(first.Version, snapshot.Version);
        Assert.Equal(3, manualControl.GetAudit("catalog").Count);

        // A replayed command identity never re-applies its old intent to a newer state.
        await manualControl.ResumeAsync(new("catalog", snapshot.Version, "Resume-1"), Ct);
        CircuitControlResult replay = await manualControl.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        Assert.Equal(CircuitControlOutcome.Duplicate, replay.Outcome);
        Assert.False(manualControl.GetSnapshot("catalog").IsIsolated);
    }

    [Fact]
    public async Task A_child_hold_applies_to_its_own_scope_and_a_top_level_hold_denies_before_children() {
        FakeTimeProvider clock = new();
        CircuitBreakerManualControl manualControl = new(clock);
        CountingBreaker firstInner = new();
        CountingBreaker secondInner = new();
        ManuallyControlledCircuitBreaker first = new(firstInner, manualControl, "scope-first");
        ManuallyControlledCircuitBreaker second = new(secondInner, manualControl, "scope-second");
        CompositeCircuitBreaker composite = new(first, second);
        ManuallyControlledCircuitBreaker top = new(composite, manualControl, "scope-top");

        CircuitControlResult isolatedFirst = await manualControl.IsolateAsync(new("scope-first", 0, "isolate-first"), Ct);
        Assert.False((await composite.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(0, secondInner.Acquisitions);
        Assert.True((await second.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(1, secondInner.Acquisitions);
        await manualControl.ResumeAsync(new("scope-first", isolatedFirst.Version, "Resume-first"), Ct);

        CircuitControlResult isolatedTop = await manualControl.IsolateAsync(new("scope-top", 0, "isolate-top"), Ct);
        int firstBefore = firstInner.Acquisitions;
        int secondBefore = secondInner.Acquisitions;
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() =>
            top.ExecuteAsync("read", _ => ValueTask.FromResult(1), Ct).AsTask());
        Assert.Equal(firstBefore, firstInner.Acquisitions);
        Assert.Equal(secondBefore, secondInner.Acquisitions);
        await manualControl.ResumeAsync(new("scope-top", isolatedTop.Version, "Resume-top"), Ct);
    }

    [Fact]
    public async Task A_manual_hold_denies_before_a_fail_open_automatic_breaker() {
        FakeTimeProvider clock = new();
        CircuitBreakerManualControl manualControl = new(clock);
        ResilientCircuitBreaker failOpen = new(new UnreachableBreaker());
        ManuallyControlledCircuitBreaker breaker = new(failOpen, manualControl, "catalog");

        // Fail-open allows when only automatic bookkeeping is unavailable.
        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);

        CircuitControlResult isolated = await manualControl.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        Assert.False((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() =>
            breaker.ExecuteAsync("read", _ => ValueTask.FromResult(1), Ct).AsTask());

        await manualControl.ResumeAsync(new("catalog", isolated.Version, "Resume-1"), Ct);
        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(7, await breaker.ExecuteAsync("read", _ => ValueTask.FromResult(7), Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_settled_attempt_is_not_recorded_as_a_failure(bool returnsValue) {
        CircuitBreakerManualControl manualControl = new(new FakeTimeProvider());
        CountingBreaker inner = new();
        ManuallyControlledCircuitBreaker breaker = new(inner, manualControl, "catalog");
        CircuitAttemptSettledException settled = new("settled");

        if(returnsValue) {
            await Assert.ThrowsAsync<CircuitAttemptSettledException>(() =>
                breaker.ExecuteAsync<int>("read", _ => ValueTask.FromException<int>(settled), Ct).AsTask());
        } else {
            await Assert.ThrowsAsync<CircuitAttemptSettledException>(() =>
                breaker.ExecuteAsync("read", _ => ValueTask.FromException(settled), Ct).AsTask());
        }

        Assert.Equal(0, inner.Failures);
        Assert.Equal(0, inner.Successes);
    }

    private sealed class CountingBreaker : ICircuitBreaker {
        private int _acquisitions, _successes, _failures;
        public int Acquisitions => Volatile.Read(ref this._acquisitions);
        public int Successes => Volatile.Read(ref this._successes);
        public int Failures => Volatile.Read(ref this._failures);

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._acquisitions);
            return ValueTask.FromResult(CircuitExecutionDecision.Allowed());
        }

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CircuitState.Closed);

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._successes);
            return ValueTask.CompletedTask;
        }

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) {
            Interlocked.Increment(ref this._failures);
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task TheConstructorExposesTheAdvisoryRetryAfter() {
        FakeTimeProvider clock = new();
        CircuitBreakerManualControl manualControl = new(clock);
        CountingBreaker inner = new();
        ManuallyControlledCircuitBreaker withDefault = new(inner, manualControl, "default");
        ManuallyControlledCircuitBreaker withExplicit = new(inner, manualControl, "explicit", TimeSpan.FromSeconds(7));
        await manualControl.IsolateAsync(new("default", 0, "isolate-default"), Ct);
        await manualControl.IsolateAsync(new("explicit", 0, "isolate-explicit"), Ct);

        Assert.Equal(TimeSpan.FromSeconds(1), (await withDefault.TryAcquireAsync("read", Ct)).RetryAfter);
        Assert.Equal(TimeSpan.FromSeconds(7), (await withExplicit.TryAcquireAsync("read", Ct)).RetryAfter);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ManuallyControlledCircuitBreaker(inner, manualControl, "negative", TimeSpan.FromSeconds(-1)));
    }

    private sealed class UnreachableBreaker : ICircuitBreaker {
        private static IOException Failure() => new("counter store unreachable");

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
    }
}
