using Microsoft.Extensions.Time.Testing;
using Wiaoj.Primitives;
using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Retry;

// Physical attempts across composed retry layers, with and without one shared allowance.
public sealed class ComposedRetryBudgetTests {
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Nested_retry_layers_sharing_one_budget_stay_at_initial_plus_capacity() {
        FakeTimeProvider time = new();
        const int capacity = 3;
        IRetryBudget budget = RetryBudget.Local(capacity, Window, time);
        InvalidOperationException failure = new("origin unavailable");
        int unguardedCalls = 0, guardedCalls = 0;

        IResiliencePipeline unguarded = ResiliencePipeline.Builder
            .AddRetry(RetryWithoutBudget(2, time))
            .AddRetry(RetryWithoutBudget(2, time))
            .Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => unguarded.ExecuteAsync("uncapped", _ => {
            unguardedCalls++;
            return ValueTask.FromException<int>(failure);
        }, Ct).AsTask());

        IResiliencePipeline guarded = ResiliencePipeline.Builder
            .AddRetry(Retry(budget, 2, time))
            .AddRetry(Retry(budget, 2, time))
            .Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => guarded.ExecuteAsync("capped", _ => {
            guardedCalls++;
            return ValueTask.FromException<int>(failure);
        }, Ct).AsTask());

        Assert.Equal(9, unguardedCalls);
        Assert.Equal(1 + capacity, guardedCalls);
        Assert.True(guardedCalls < unguardedCalls);
    }

    [Fact]
    public async Task Each_admitted_extra_attempt_spends_once_and_a_denial_keeps_the_triggering_failure() {
        FakeTimeProvider time = new();
        CountingBudget budget = new(RetryBudget.Local(1, Window, time));
        InvalidOperationException first = new("first");
        InvalidOperationException second = new("second");
        ScriptedOperation<int> operation = new ScriptedOperation<int>()
            .ThenStorageError(first)
            .ThenStorageError(second);
        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddRetry(Retry(budget, maxAttempts: 2, time))
            .Build();

        Assert.Same(second, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.ExecuteAsync("catalog", token => operation.InvokeAsync(token), Ct).AsTask()));
        Assert.Equal(2, operation.Invocations);
        Assert.Equal(1, budget.Admissions);
        Assert.Equal(2, budget.Checks);
    }

    [Fact]
    public async Task A_failure_during_admission_propagates_without_an_extra_attempt() {
        FakeTimeProvider time = new();
        IOException admissionFailure = new("budget unavailable");
        InvalidOperationException operationFailure = new("origin unavailable");
        ScriptedOperation<int> operation = new ScriptedOperation<int>().ThenStorageError(operationFailure);
        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddRetry(Retry(new ThrowingBudget(admissionFailure), maxAttempts: 2, time))
            .Build();

        Assert.Same(admissionFailure, await Assert.ThrowsAsync<IOException>(() =>
            pipeline.ExecuteAsync("catalog", token => operation.InvokeAsync(token), Ct).AsTask()));
        Assert.Equal(1, operation.Invocations);
    }

    [Fact]
    public void Inspection_reports_each_retry_layer_so_double_registration_is_detectable() {
        IResiliencePipeline pipeline = ResiliencePipeline.Builder
            .AddRetry(new RetryOptions { MaxRetryAttempts = 1 })
            .AddRetry(new RetryOptions { MaxRetryAttempts = 1 })
            .Build();

        Assert.True(pipeline.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> steps));
        Assert.Equal(2, steps.Count(static step => step.Kind == ResiliencePipelineStepKind.Retry));
    }

    private static RetryStrategy Retry(IRetryBudget budget, int maxAttempts, TimeProvider time) {
        RetryOptions options = Options(maxAttempts);
        options.UseRetryBudget(budget);
        return new RetryStrategy(options, time);
    }

    private static RetryStrategy RetryWithoutBudget(int maxAttempts, TimeProvider time) =>
        new(Options(maxAttempts), time);

    private static RetryOptions Options(int maxAttempts) => new() {
        MaxRetryAttempts = maxAttempts,
        Delay = TimeSpan.Zero,
        Jitter = Percentage.Zero
    };

    private sealed class CountingBudget(IRetryBudget inner) : IRetryBudget {
        private int _checks, _admissions;
        public int Checks => Volatile.Read(ref this._checks);
        public int Admissions => Volatile.Read(ref this._admissions);

        public async ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            Interlocked.Increment(ref this._checks);
            bool admitted = await inner.TrySpendAsync(cancellationToken);
            if(admitted) {
                Interlocked.Increment(ref this._admissions);
            }

            return admitted;
        }
    }

    private sealed class ThrowingBudget(Exception failure) : IRetryBudget {
        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) =>
            ValueTask.FromException<bool>(failure);
    }
}
