using Microsoft.Extensions.Time.Testing;
using Wiaoj.Preconditions.Exceptions;
using Wiaoj.Primitives;

namespace Wiaoj.Resilience.Tests.Unit.Retry;

public sealed class RetryBudgetTests {
    [Fact]
    public async Task Local_scope_admits_only_its_capacity_under_concurrency_then_replenishes() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IRetryBudget shared = RetryBudget.Local(3, TimeSpan.FromSeconds(8), time);
        IRetryBudget other = RetryBudget.Local(3, TimeSpan.FromSeconds(8), time);

        bool[] admissions = await Task.WhenAll(Enumerable.Range(0, 64)
            .Select(_ => Task.Run(async () => await shared.TrySpendAsync(ct), ct)));
        Assert.Equal(3, admissions.Count(static allowed => allowed));
        Assert.True(await other.TrySpendAsync(ct));

        time.Advance(TimeSpan.FromSeconds(8) - TimeSpan.FromTicks(1));
        Assert.False(await shared.TrySpendAsync(ct));
        time.Advance(TimeSpan.FromTicks(1));
        Assert.True(await shared.TrySpendAsync(ct));
    }

    [Fact]
    public async Task Initial_and_non_retryable_attempts_do_not_spend_budget() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ObservedBudget budget = new(allow: false);
        RetryStrategy strategy = new(NewOptions(budget));

        Assert.Equal(200, await strategy.ExecuteAsync("candidate", static _ => ValueTask.FromResult(200), ct));
        ArgumentException error = new("not retryable");
        Assert.Same(error, await Assert.ThrowsAsync<ArgumentException>(() => strategy.ExecuteAsync("candidate",
            _ => ValueTask.FromException(error), ct).AsTask()));
        Assert.Equal(0, budget.Checks);
    }

    [Fact]
    public async Task Budget_denial_returns_triggering_result_or_exception_without_an_extra_call() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ObservedBudget budget = new(allow: false);
        RetryStrategy strategy = new(NewOptions(budget));
        int calls = 0;
        object failure = new();
        object result = await strategy.ExecuteAsync("candidate", _ => {
            calls++;
            return ValueTask.FromResult(failure);
        }, _ => true, ct);
        Assert.Same(failure, result);
        Assert.Equal(1, calls);

        InvalidOperationException error = new("retryable");
        Assert.Same(error, await Assert.ThrowsAsync<InvalidOperationException>(() => strategy.ExecuteAsync("candidate", _ => {
            calls++;
            return ValueTask.FromException(error);
        }, ct).AsTask()));
        Assert.Equal(2, calls);
        Assert.Equal(2, budget.Checks);
    }

    [Fact]
    public async Task Cancellation_during_backoff_never_spends_or_dispatches_the_retry() {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        ObservedBudget budget = new(allow: true);
        FakeTimeProvider time = new();
        RetryOptions options = NewOptions(budget);
        options.Delay = TimeSpan.FromSeconds(5);
        RetryStrategy strategy = new(options, time);
        int calls = 0;

        Task<int> pending = strategy.ExecuteAsync("candidate", _ => {
            calls++;
            return ValueTask.FromResult(503);
        }, result => result == 503, cancellation.Token).AsTask();

        Assert.False(pending.IsCompleted);
        Assert.Equal(1, calls);
        Assert.Equal(0, budget.Checks);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, calls);
        Assert.Equal(0, budget.Checks);
    }

    [Fact]
    public async Task Budget_is_spent_after_backoff_and_shared_from_copied_options() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider time = new();
        IRetryBudget budget = RetryBudget.Local(1, TimeSpan.FromSeconds(20), time);
        RetryOptions options = NewOptions(budget);
        options.Delay = TimeSpan.FromSeconds(5);
        RetryStrategy first = new(options, time);
        RetryStrategy second = new(options.Merge(new RetryOptions()), time);
        int calls = 0;

        Task<int> pending = first.ExecuteAsync("one", _ => ValueTask.FromResult(++calls == 1 ? 503 : 200),
            result => result == 503, ct).AsTask();
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, calls);

        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(200, await pending.WaitAsync(ct));
        Assert.Equal(2, calls);

        Task<int> rejected = second.ExecuteAsync("another-operation-key", _ => {
            calls++;
            return ValueTask.FromResult(503);
        }, result => result == 503, ct).AsTask();
        time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(503, await rejected.WaitAsync(ct));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task Merge_can_replace_the_budget_without_mutating_the_inherited_policy() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ObservedBudget inherited = new(allow: false);
        ObservedBudget replacement = new(allow: true);
        RetryOptions original = NewOptions(inherited);
        RetryOptions layer = new();
        layer.UseRetryBudget(replacement);

        int calls = 0;
        int retried = await new RetryStrategy(original.Merge(layer)).ExecuteAsync("candidate", _ =>
            ValueTask.FromResult(++calls == 1 ? 503 : 200), status => status == 503, ct);
        Assert.Equal(200, retried);
        Assert.Equal(1, replacement.Checks);
        Assert.Equal(0, inherited.Checks);

        int rejected = await new RetryStrategy(original).ExecuteAsync("candidate", static _ =>
            ValueTask.FromResult(503), status => status == 503, ct);
        Assert.Equal(503, rejected);
        Assert.Equal(1, inherited.Checks);
    }

    [Fact]
    public async Task Explicit_disable_clears_inherited_budget_and_survives_clone_and_merge() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        ObservedBudget inherited = new(allow: false);
        RetryOptions baseline = NewOptions(inherited);
        RetryOptions disabled = new();
        disabled.DisableRetryBudget();
        RetryOptions merged = baseline.Merge(baseline.Merge(disabled.DeepClone()).DeepClone()).Merge(new RetryOptions());

        int calls = 0;
        int result = await new RetryStrategy(merged).ExecuteAsync("candidate", _ =>
            ValueTask.FromResult(++calls == 1 ? 503 : 200), status => status == 503, ct);
        Assert.Equal(200, result);
        Assert.Equal(0, inherited.Checks);
    }

    [Fact]
    public void UseRetryBudget_rejects_a_null_budget() {
        RetryOptions options = new();
        Assert.Throws<PrecaArgumentNullException>("budget", () => options.UseRetryBudget(null!));
    }

    private static RetryOptions NewOptions(IRetryBudget budget) {
        RetryOptions options = new() { Delay = TimeSpan.Zero, Jitter = Percentage.Zero };
        options.UseRetryBudget(budget);
        return options;
    }

    private sealed class ObservedBudget(bool allow) : IRetryBudget {
        public int Checks { get; private set; }

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            this.Checks++;
            return ValueTask.FromResult(allow);
        }
    }
}
