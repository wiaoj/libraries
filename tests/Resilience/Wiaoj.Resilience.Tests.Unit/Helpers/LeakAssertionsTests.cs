using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Resilience.Tests.Unit.Helpers;

public sealed class LeakAssertionsTests {
    [Fact]
    public void APendingTimerIsReportedUntilItIsDisposed() {
        TrackingTimeProvider time = new(new FakeTimeProvider());
        ITimer timer = time.CreateTimer(static _ => { }, state: null, System.Threading.Timeout.InfiniteTimeSpan, System.Threading.Timeout.InfiniteTimeSpan);

        Assert.Equal(1, time.PendingTimers);
        Assert.ThrowsAny<Exception>(() => LeakAssertions.AssertNoPendingTimers(time));
        timer.Dispose();
        Assert.Equal(0, time.PendingTimers);
        LeakAssertions.AssertNoPendingTimers(time);
    }

    [Fact]
    public async Task AFiredOneShotTimerIsStillPendingUntilItsOwnerDisposesIt() {
        FakeTimeProvider clock = new();
        TrackingTimeProvider time = new(clock);
        TaskCompletionSource fired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ITimer timer = time.CreateTimer(_ => fired.TrySetResult(), state: null, TimeSpan.FromSeconds(1), System.Threading.Timeout.InfiniteTimeSpan);

        clock.Advance(TimeSpan.FromSeconds(1));
        await fired.Task;
        Assert.Equal(1, time.PendingTimers);
        timer.Dispose();
        Assert.Equal(0, time.PendingTimers);
    }

    [Fact]
    public async Task PendingBackgroundWorkIsReportedUntilItCompletes() {
        TaskCompletionSource work = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Assert.ThrowsAny<Exception>(() => LeakAssertions.AssertCompleted(work.Task));
        work.SetResult();
        await work.Task;
        LeakAssertions.AssertCompleted(work.Task);
    }

    [Fact]
    public void ATrackedResourceIsReportedUntilItIsDisposed() {
        DisposalProbe resource = DisposalProbe.Wrap(new CancellationTokenSource());

        Assert.ThrowsAny<Exception>(() => LeakAssertions.AssertDisposed(resource));
        resource.Dispose();
        LeakAssertions.AssertDisposed(resource);
    }

    [Fact]
    public async Task ASecondCleanupFailureIsAttachedToTheOriginalFailure() {
        InvalidOperationException original = new("first assertion");
        TaskCompletionSource work = new(TaskCreationOptions.RunContinuationsAsynchronously);

        LeakAssertions.AssertCompleted(original, work.Task);
        Assert.True(original.Data.Contains(LeakAssertions.CleanupFailureDataKey));

        work.SetResult();
        await work.Task;
    }
}
