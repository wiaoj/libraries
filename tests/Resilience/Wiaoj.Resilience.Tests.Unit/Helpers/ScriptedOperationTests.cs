using Wiaoj.Resilience.Tests.Unit.Helpers;

namespace Wiaoj.Resilience.Tests.Unit.Helpers;

public sealed class ScriptedOperationTests {
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReplaysStepsInOrderAndReportsProgress() {
        ScriptedOperation<int> script = new ScriptedOperation<int>().Then(1).Then(2).Then(3);

        int first = await script.InvokeAsync(Ct);
        int second = await script.InvokeAsync(Ct);
        int third = await script.InvokeAsync(Ct);
        Assert.Equal([1, 2, 3], new[] { first, second, third });
        Assert.Equal(3, script.Invocations);
        Assert.Equal(0, script.Remaining);
    }

    [Fact]
    public async Task AScriptedFailurePropagatesAndDoesNotConsumeLaterSteps() {
        InvalidOperationException failure = new("scripted");
        ScriptedOperation<int> script = new ScriptedOperation<int>().ThenThrow(failure).Then(2);

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => script.InvokeAsync(Ct).AsTask()));
        Assert.Equal(2, await script.InvokeAsync(Ct));
    }

    [Fact]
    public async Task APausedStepCompletesOnlyAfterTheGateResumes() {
        TestPauseGate gate = new(TimeSpan.FromSeconds(10));
        ScriptedOperation<string> script = new ScriptedOperation<string>().ThenPause(gate, "after-pause");
        Task<string> pending = script.InvokeAsync(Ct).AsTask();

        await gate.WaitUntilPausedAsync(Ct);
        Assert.False(pending.IsCompleted);
        await gate.ResumeAndDrainAsync(pending, originalFailure: null);

        Assert.Equal("after-pause", await pending);
    }

    [Fact]
    public async Task AWaitedStepObservesCancellation() {
        ScriptedOperation<int> script = new ScriptedOperation<int>().ThenWaitForCancellation();
        using CancellationTokenSource canceled = new();

        ValueTask<int> pending = script.InvokeAsync(canceled.Token);
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.AsTask());
    }

    [Fact]
    public async Task ExhaustionIsExplicitRatherThanHanging() {
        ScriptedOperation<int> script = new ScriptedOperation<int>().Then(1);
        Assert.Equal(1, await script.InvokeAsync(Ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() => script.InvokeAsync(Ct).AsTask());
        Assert.Equal(2, script.Invocations);
    }
}
