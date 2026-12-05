using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit;

public sealed class HedgingTests {
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task FastPrimaryDoesNotSpendOrStartSecondary() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => ValueTask.FromResult(200), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromResult(200);
        });

        Assert.Equal(200, await WaitAsync(run.Result));
        await WaitAsync(run.Drained);
        time.Advance(Deadline);
        Assert.Equal(0, budget.Calls);
        Assert.Equal(0, Volatile.Read(ref secondaryCalls));
    }

    [Fact]
    public async Task SecondaryWinsButPrimaryRetainsItsLeaseUntilItActuallyStops() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        TaskCompletionSource<bool> primaryCanFinish = Signal<bool>();
        TaskCompletionSource<bool> primaryCanceled = Signal<bool>();
        TaskCompletionSource<bool> secondaryStarted = Signal<bool>();
        int activePrimary = 0;
        HedgeExecution<int> run = Start(time, budget, async token => {
            Interlocked.Increment(ref activePrimary);
            try {
                using CancellationTokenRegistration registered = token.Register(() => primaryCanceled.TrySetResult(true));
                await primaryCanFinish.Task.ConfigureAwait(false);
                throw new InvalidOperationException("Late loser failure");
            }
            finally {
                Interlocked.Decrement(ref activePrimary);
            }
        }, _ => {
            Assert.Equal(1, budget.Calls);
            secondaryStarted.TrySetResult(true);
            return ValueTask.FromResult(201);
        });

        try {
            Assert.Equal(1, Volatile.Read(ref activePrimary));
            time.Advance(Delay - TimeSpan.FromMilliseconds(1));
            Assert.False(secondaryStarted.Task.IsCompleted);
            time.Advance(TimeSpan.FromMilliseconds(1));
            await WaitAsync(secondaryStarted.Task);
            Assert.Equal(201, await WaitAsync(run.Result));
            await WaitAsync(primaryCanceled.Task);
            Assert.False(run.Drained.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref activePrimary));
        }
        finally {
            primaryCanFinish.TrySetResult(true);
            await WaitAsync(run.Drained);
        }
        Assert.Equal(0, Volatile.Read(ref activePrimary));
        Assert.Equal(201, await WaitAsync(run.Result));
        Assert.Equal(1, budget.Calls);
    }

    [Fact]
    public async Task TwoFailuresPreserveTheOriginalPrimaryException() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        InvalidOperationException primaryError = new("primary");
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => ValueTask.FromException<int>(primaryError), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromException<int>(new ArgumentException("secondary"));
        });

        Assert.False(run.Result.IsCompleted);
        time.Advance(Delay);
        Assert.Same(primaryError, await Assert.ThrowsAsync<InvalidOperationException>(() => WaitAsync(run.Result)));
        await WaitAsync(run.Drained);
        Assert.Equal(1, Volatile.Read(ref secondaryCalls));
        Assert.Equal(1, budget.Calls);
    }

    [Fact]
    public async Task TwoRejectedResultsPreserveThePrimaryEvenIfSecondaryReturnsFirst() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        TaskCompletionSource<int> primary = Signal<int>();
        TaskCompletionSource<int> secondaryStarted = Signal<int>();
        HedgeExecution<int> run = Start(time, budget, _ => new(primary.Task), _ => {
            secondaryStarted.TrySetResult(504);
            return ValueTask.FromResult(504);
        });
        time.Advance(Delay);
        await WaitAsync(secondaryStarted.Task);
        Assert.False(run.Result.IsCompleted);
        primary.TrySetResult(503);
        Assert.Equal(503, await WaitAsync(run.Result));
        await WaitAsync(run.Drained);
    }

    [Fact]
    public async Task BudgetDenialReturnsThePrimaryFailureWithoutDispatching() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new(_ => ValueTask.FromResult(false));
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => ValueTask.FromResult(503), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromResult(201);
        });

        time.Advance(Delay);
        Assert.Equal(503, await WaitAsync(run.Result));
        await WaitAsync(run.Drained);
        Assert.Equal(1, budget.Calls);
        Assert.Equal(0, Volatile.Read(ref secondaryCalls));
    }

    [Fact]
    public async Task BudgetFailureIsNotTreatedAsExtraAdmission() {
        FakeTimeProvider time = new();
        IOException budgetFailure = new("budget unavailable");
        RecordingBudget budget = new(_ => ValueTask.FromException<bool>(budgetFailure));
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => ValueTask.FromResult(503), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromResult(200);
        });

        time.Advance(Delay);
        Assert.Same(budgetFailure, await Assert.ThrowsAsync<IOException>(() => WaitAsync(run.Result)));
        await WaitAsync(run.Drained);
        Assert.Equal(0, Volatile.Read(ref secondaryCalls));
    }

    [Fact]
    public async Task ConfirmedQuotaDoesNotRepeatEvenIfBudgetWouldAllowIt() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => ValueTask.FromResult(429), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromResult(201);
        });

        Assert.Equal(429, await WaitAsync(run.Result));
        await WaitAsync(run.Drained);
        time.Advance(Deadline);
        Assert.Equal(0, budget.Calls);
        Assert.Equal(0, Volatile.Read(ref secondaryCalls));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(429)]
    public async Task PrimaryFinishingDuringAdmissionPreventsLateDispatch(int status) {
        FakeTimeProvider time = new();
        TaskCompletionSource<bool> admission = Signal<bool>();
        TaskCompletionSource<int> primary = Signal<int>();
        RecordingBudget budget = new(_ => new(admission.Task));
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => new(primary.Task), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromResult(201);
        });

        try {
            time.Advance(Delay);
            await WaitAsync(budget.Started);
            primary.TrySetResult(status);
            Assert.Equal(status, await WaitAsync(run.Result));
            Assert.False(run.Drained.IsCompleted);
        }
        finally {
            admission.TrySetResult(true);
            await WaitAsync(run.Drained);
        }
        Assert.Equal(1, budget.Calls);
        Assert.Equal(0, Volatile.Read(ref secondaryCalls));
    }

    [Fact]
    public async Task SecondaryQuotaStopsWaitingForAnAlreadyRunningPrimary() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        TaskCompletionSource<int> primary = Signal<int>();
        HedgeExecution<int> run = Start(time, budget, _ => new(primary.Task), _ => ValueTask.FromResult(429));

        try {
            time.Advance(Delay);
            Assert.Equal(429, await WaitAsync(run.Result));
            Assert.False(run.Drained.IsCompleted);
        }
        finally {
            primary.TrySetResult(200);
            await WaitAsync(run.Drained);
        }
        Assert.Equal(429, await WaitAsync(run.Result));
        Assert.Equal(1, budget.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlineAndCallerCancellationStopWaitingDuringAdmission(bool cancelCaller) {
        FakeTimeProvider time = new();
        TaskCompletionSource<bool> admission = Signal<bool>();
        TaskCompletionSource<int> primary = Signal<int>();
        RecordingBudget budget = new(_ => new(admission.Task));
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        int secondaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => new(primary.Task), _ => {
            Interlocked.Increment(ref secondaryCalls);
            return ValueTask.FromResult(201);
        }, caller.Token);

        try {
            time.Advance(Delay);
            await WaitAsync(budget.Started);
            if(cancelCaller)
                caller.Cancel();
            time.Advance(Deadline - Delay);
            if(cancelCaller) {
                OperationCanceledException error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitAsync(run.Result));
                Assert.Equal(caller.Token, error.CancellationToken);
            }
            else {
                TimeoutException timeout = await Assert.ThrowsAsync<TimeoutException>(() => WaitAsync(run.Result));
                Assert.Equal("The total hedging deadline expired.", timeout.Message);
            }
            Assert.False(run.Drained.IsCompleted);
        }
        finally {
            primary.TrySetResult(200);
            admission.TrySetResult(true);
            await WaitAsync(run.Drained);
        }
        Assert.Equal(0, Volatile.Read(ref secondaryCalls));
    }

    [Fact]
    public async Task CrossingBothTimerBoundariesAtOnceNeverSpends() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        TaskCompletionSource<int> primary = Signal<int>();
        HedgeExecution<int> run = Start(time, budget, _ => new(primary.Task),
            _ => throw new InvalidOperationException("No attempt may start at the deadline."));

        try {
            time.Advance(Deadline);
            TimeoutException timeout = await Assert.ThrowsAsync<TimeoutException>(() => WaitAsync(run.Result));
            Assert.Equal("The total hedging deadline expired.", timeout.Message);
            Assert.Equal(0, budget.Calls);
        }
        finally {
            primary.TrySetResult(200);
            await WaitAsync(run.Drained);
        }
    }

    [Fact]
    public async Task PreCanceledCallerNeverStartsPrimary() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        using CancellationTokenSource caller = new();
        caller.Cancel();
        int primaryCalls = 0;
        HedgeExecution<int> run = Start(time, budget, _ => {
            Interlocked.Increment(ref primaryCalls);
            return ValueTask.FromResult(200);
        }, _ => ValueTask.FromResult(201), caller.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WaitAsync(run.Result));
        await WaitAsync(run.Drained);
        Assert.Equal(0, Volatile.Read(ref primaryCalls));
        Assert.Equal(0, budget.Calls);
    }

    [Fact]
    public void DuplicateEndpointsAndUnconfirmedReplayFailBeforeInvocation() {
        FakeTimeProvider time = new();
        RecordingBudget budget = new();
        HedgeOptions options = new(Delay, Deadline, time, budget);
        int calls = 0;
        HedgeEndpoint<int> primary = new("same", _ => {
            Interlocked.Increment(ref calls);
            return ValueTask.FromResult(200);
        });
        HedgeEndpoint<int> other = new("distinct", _ => ValueTask.FromResult(201));
        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Hedging.Start<int>(HedgeReplaySafety.Unspecified, primary, other, options, Classify, token));
        Assert.Throws<ArgumentException>(() =>
            Hedging.Start<int>(HedgeReplaySafety.ReplaySafe, primary, primary, options, Classify, token));
        Assert.Equal(0, Volatile.Read(ref calls));
        Assert.Equal(0, budget.Calls);
    }

    private static HedgeExecution<int> Start(
        FakeTimeProvider time,
        RecordingBudget budget,
        Func<CancellationToken, ValueTask<int>> primary,
        Func<CancellationToken, ValueTask<int>> secondary,
        CancellationToken? token = null) =>
        Hedging.Start<int>(HedgeReplaySafety.ReplaySafe, new("primary", primary), new("secondary", secondary),
            new(Delay, Deadline, time, budget), Classify, token ?? TestContext.Current.CancellationToken);

    private static HedgeOutcome Classify(int status) => status switch {
        429 => HedgeOutcome.QuotaRejected,
        >= 200 and < 300 => HedgeOutcome.Accept,
        _ => HedgeOutcome.Reject,
    };

    private static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task WaitAsync(Task task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    private static Task<T> WaitAsync<T>(Task<T> task) =>
        task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    private sealed class RecordingBudget(Func<CancellationToken, ValueTask<bool>>? admission = null) : IRetryBudget {
        private readonly TaskCompletionSource<bool> _started = Signal<bool>();
        private int _calls;

        public int Calls => Volatile.Read(ref this._calls);
        public Task Started => this._started.Task;

        public ValueTask<bool> TrySpendAsync(CancellationToken cancellationToken) {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref this._calls);
            this._started.TrySetResult(true);
            return admission is null ? ValueTask.FromResult(true) : admission(cancellationToken);
        }
    }
}
