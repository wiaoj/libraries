using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit.CircuitBreaker;

public sealed class CircuitAdministrationTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Isolate_denies_admission_and_reset_restores_it() {
        FakeTimeProvider clock = new();
        CircuitAdministration administration = new(clock);
        CountingBreaker inner = new();
        AdministrableCircuitBreaker breaker = new(inner, administration, "catalog");

        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        CircuitAdministrationResult isolated = await administration.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        Assert.Equal(CircuitAdministrationOutcome.Applied, isolated.Outcome);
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

        CircuitAdministrationResult reset = await administration.ResetAsync(new("catalog", isolated.Version, "reset-1"), Ct);
        Assert.Equal(CircuitAdministrationOutcome.Applied, reset.Outcome);
        Assert.False(reset.IsIsolated);
        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(CircuitState.Closed, await breaker.GetStateAsync("read", Ct));
        Assert.Equal(2, inner.Acquisitions);
    }

    [Fact]
    public async Task A_stale_callback_from_before_isolate_and_reset_cannot_change_circuit_state() {
        FakeTimeProvider clock = new();
        CircuitAdministration administration = new(clock);
        CountingBreaker inner = new();
        AdministrableCircuitBreaker breaker = new(inner, administration, "catalog");
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task pending = breaker.ExecuteAsync("read", async _ => {
            entered.TrySetResult();
            await release.Task;
            throw new InvalidOperationException("late failure");
        }, Ct).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(0, inner.Failures);

        CircuitAdministrationResult isolated = await administration.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        CircuitAdministrationResult reset = await administration.ResetAsync(new("catalog", isolated.Version, "reset-1"), Ct);
        release.SetResult();

        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.Equal(0, inner.Failures);
        Assert.Equal(1, inner.Acquisitions);
        Assert.Contains(administration.GetAudit("catalog"), entry =>
            entry.Action == CircuitAdministrationAction.FencedOutcome
            && entry.Outcome == CircuitAdministrationOutcome.Fenced
            && entry.ExpectedVersion == 0
            && entry.Version == reset.Version);
    }

    [Fact]
    public async Task A_duplicate_command_returns_its_original_outcome_and_a_stale_command_changes_nothing() {
        FakeTimeProvider clock = new();
        CircuitAdministration administration = new(clock);

        CircuitAdministrationResult first = await administration.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        CircuitAdministrationResult duplicate = await administration.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        CircuitAdministrationResult staleReset = await administration.ResetAsync(new("catalog", 0, "reset-stale"), Ct);

        Assert.Equal(CircuitAdministrationOutcome.Applied, first.Outcome);
        Assert.Equal(CircuitAdministrationOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal(first.Version, duplicate.Version);
        Assert.True(duplicate.IsIsolated);
        Assert.Equal(CircuitAdministrationOutcome.StaleVersion, staleReset.Outcome);
        CircuitAdministrationSnapshot snapshot = administration.GetSnapshot("catalog");
        Assert.True(snapshot.IsIsolated);
        Assert.Equal(first.Version, snapshot.Version);
        Assert.Equal(3, administration.GetAudit("catalog").Count);

        // A replayed command identity never re-applies its old intent to a newer state.
        await administration.ResetAsync(new("catalog", snapshot.Version, "reset-1"), Ct);
        CircuitAdministrationResult replay = await administration.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        Assert.Equal(CircuitAdministrationOutcome.Duplicate, replay.Outcome);
        Assert.False(administration.GetSnapshot("catalog").IsIsolated);
    }

    [Fact]
    public async Task A_child_hold_applies_to_its_own_scope_and_a_top_level_hold_denies_before_children() {
        FakeTimeProvider clock = new();
        CircuitAdministration administration = new(clock);
        CountingBreaker firstInner = new();
        CountingBreaker secondInner = new();
        AdministrableCircuitBreaker first = new(firstInner, administration, "scope-first");
        AdministrableCircuitBreaker second = new(secondInner, administration, "scope-second");
        CompositeCircuitBreaker composite = new(first, second);
        AdministrableCircuitBreaker top = new(composite, administration, "scope-top");

        CircuitAdministrationResult isolatedFirst = await administration.IsolateAsync(new("scope-first", 0, "isolate-first"), Ct);
        Assert.False((await composite.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(0, secondInner.Acquisitions);
        Assert.True((await second.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(1, secondInner.Acquisitions);
        await administration.ResetAsync(new("scope-first", isolatedFirst.Version, "reset-first"), Ct);

        CircuitAdministrationResult isolatedTop = await administration.IsolateAsync(new("scope-top", 0, "isolate-top"), Ct);
        int firstBefore = firstInner.Acquisitions;
        int secondBefore = secondInner.Acquisitions;
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() =>
            top.ExecuteAsync("read", _ => ValueTask.FromResult(1), Ct).AsTask());
        Assert.Equal(firstBefore, firstInner.Acquisitions);
        Assert.Equal(secondBefore, secondInner.Acquisitions);
        await administration.ResetAsync(new("scope-top", isolatedTop.Version, "reset-top"), Ct);
    }

    [Fact]
    public async Task A_manual_hold_denies_before_a_fail_open_automatic_breaker() {
        FakeTimeProvider clock = new();
        CircuitAdministration administration = new(clock);
        ResilientCircuitBreaker failOpen = new(new UnreachableBreaker());
        AdministrableCircuitBreaker breaker = new(failOpen, administration, "catalog");

        // Fail-open allows when only automatic bookkeeping is unavailable.
        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);

        CircuitAdministrationResult isolated = await administration.IsolateAsync(new("catalog", 0, "isolate-1"), Ct);
        Assert.False((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        await Assert.ThrowsAsync<CircuitBreakerOpenException>(() =>
            breaker.ExecuteAsync("read", _ => ValueTask.FromResult(1), Ct).AsTask());

        await administration.ResetAsync(new("catalog", isolated.Version, "reset-1"), Ct);
        Assert.True((await breaker.TryAcquireAsync("read", Ct)).IsAllowed);
        Assert.Equal(7, await breaker.ExecuteAsync("read", _ => ValueTask.FromResult(7), Ct));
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

    private sealed class UnreachableBreaker : ICircuitBreaker {
        private static IOException Failure() => new("counter store unreachable");

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) => throw Failure();
    }
}
