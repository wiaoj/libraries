using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class PollerRunnerTests {
    [Fact]
    public async Task PollResults_Busy_Active_IdleBackoff_NextAt_WorkAsExpected() {
        int step = 0;
        TaskCompletionSource tcs0 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tcs1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tcs2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tcs3 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tcs4 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tcs5 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("adaptive", (sp, _) => {
                int s = Interlocked.Increment(ref step);
                switch(s) {
                    case 1: tcs0.TrySetResult(); return ValueTask.FromResult(PollResult.Busy);
                    case 2: tcs1.TrySetResult(); return ValueTask.FromResult(PollResult.Active);
                    case 3: tcs2.TrySetResult(); return ValueTask.FromResult(PollResult.Idle);
                    case 4: tcs3.TrySetResult(); return ValueTask.FromResult(PollResult.Idle);
                    case 5: tcs4.TrySetResult(); return ValueTask.FromResult(PollResult.NextAt(sp.GetRequiredService<TimeProvider>().GetUtcNow().AddMinutes(5)));
                    default: tcs5.TrySetResult(); return ValueTask.FromResult(PollResult.Idle);
                }
            }, o => {
                o.Jitter = 0;
                o.ActiveInterval = TimeSpan.FromSeconds(2);
                o.IdleMin = TimeSpan.FromSeconds(1);
                o.MaxSleep = TimeSpan.FromSeconds(10);
            }));

        CancellationToken ct = TestContext.Current.CancellationToken;
        TimeSpan active = TimeSpan.FromSeconds(2);
        TimeSpan idle = TimeSpan.FromSeconds(1);
        TimeSpan capped = TimeSpan.FromSeconds(10);
        long beforeActive = harness.Clock.TimerCount(active);
        await harness.StartAsync(ct);

        // Busy -> immediately runs step 2 without advancing clock.
        await tcs0.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        await tcs1.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // Sleeping is a status snapshot, not a signal that Task.Delay has registered with the virtual clock.
        await harness.WaitForSleepTimerAsync("adaptive", active, beforeActive, ct);
        long beforeIdle = harness.Clock.TimerCount(idle);
        harness.Clock.Advance(active);
        await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // Idle #1 -> waits 1s.
        await harness.WaitForSleepTimerAsync("adaptive", idle, beforeIdle, ct);
        long beforeSecondIdle = harness.Clock.TimerCount(active);
        harness.Clock.Advance(idle);
        await tcs3.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // Idle #2 -> waits 2s; the preceding Active timer has the same duration and must not count.
        await harness.WaitForSleepTimerAsync("adaptive", active, beforeSecondIdle, ct);
        harness.Clock.Advance(idle);
        Assert.False(tcs4.Task.IsCompleted);
        long beforeNextAt = harness.Clock.TimerCount(capped);
        harness.Clock.Advance(idle);
        await tcs4.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);

        // NextAt(+5m) is clamped to MaxSleep (10s).
        await harness.WaitForSleepTimerAsync("adaptive", capped, beforeNextAt, ct);
        harness.Clock.Advance(capped);
        await tcs5.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
    }

    [Fact]
    public async Task ErrorBackoff_DoublesUpToMax_AndResetsOnSuccess() {
        int attempt = 0;
        TaskCompletionSource err1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource err2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource ok3 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("errors", _ => {
                int a = Interlocked.Increment(ref attempt);
                if(a == 1) { err1.TrySetResult(); throw new InvalidOperationException("boom-1"); }
                if(a == 2) { err2.TrySetResult(); throw new OperationCanceledException("http timeout"); } // non-shutdown OCE -> error!
                ok3.TrySetResult();
                return ValueTask.FromResult(PollResult.Idle);
            }, o => {
                o.Jitter = 0;
                o.ErrorBackoff = TimeSpan.FromSeconds(3);
                o.MaxErrorBackoff = TimeSpan.FromSeconds(5);
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await err1.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("errors").State == PollerState.Sleeping);
        Assert.Equal(1, harness.Control.GetStatus("errors").ConsecutiveErrors);
        Assert.Equal("boom-1", harness.Control.GetStatus("errors").LastError);

        harness.Clock.Advance(TimeSpan.FromSeconds(3));
        await err2.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("errors").State == PollerState.Sleeping);
        Assert.Equal(2, harness.Control.GetStatus("errors").ConsecutiveErrors);

        // 2nd error backoff: 6s clamped to MaxErrorBackoff (5s)
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await ok3.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("errors").State == PollerState.Sleeping);
        PollerStatus status = harness.Control.GetStatus("errors");
        Assert.Equal(0, status.ConsecutiveErrors);
        Assert.Null(status.LastError);
    }

    [Fact]
    public async Task Pause_Resume_Wake_WakeAt_ControlLoopCorrectly() {
        int ticks = 0;
        TaskCompletionSource tick1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tick2 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tick3 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("ctrl", _ => {
                int n = Interlocked.Increment(ref ticks);
                if(n == 1) tick1.TrySetResult();
                if(n == 2) tick2.TrySetResult();
                if(n == 3) tick3.TrySetResult();
                return ValueTask.FromResult(PollResult.Idle);
            }, o => {
                o.Jitter = 0;
                o.IdleMin = TimeSpan.FromSeconds(30);
                o.MaxSleep = TimeSpan.FromSeconds(60);
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await tick1.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Pause while sleeping -> enters Paused state
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("ctrl").State == PollerState.Sleeping);
        harness.Control.Pause("ctrl");
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("ctrl").State == PollerState.Paused);
        Assert.True(harness.Control.GetStatus("ctrl").IsPaused);

        // Wake while paused must NOT run until resumed
        harness.Control.Wake("ctrl");
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref ticks));

        // Resume triggers immediate tick
        harness.Control.Resume("ctrl");
        await tick2.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.False(harness.Control.GetStatus("ctrl").IsPaused);

        // WakeAt(now + 5s) wakes earlier than 30s sleep
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("ctrl").State == PollerState.Sleeping);
        harness.Control.WakeAt("ctrl", harness.Clock.GetUtcNow().AddSeconds(5));
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("ctrl").NextWakeAt == harness.Clock.GetUtcNow().AddSeconds(5));

        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await tick3.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GracefulShutdown_CancelActiveTickFalse_WaitsUpToGracePeriod() {
        TaskCompletionSource tickStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseTick = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool observedCancel = false;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("grace", async ct => {
                tickStarted.TrySetResult();
                try {
                    await releaseTick.Task.WaitAsync(ct);
                } catch(OperationCanceledException) {
                    observedCancel = true;
                    throw;
                }
                return PollResult.Idle;
            }, o => {
                o.CancelActiveTickOnShutdown = false;
                o.ShutdownGracePeriod = TimeSpan.FromSeconds(5);
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await tickStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Task stopTask = harness.StopAsync(TestContext.Current.CancellationToken);
        await Task.Delay(30, TestContext.Current.CancellationToken);
        Assert.False(stopTask.IsCompleted);
        Assert.False(observedCancel);

        // Complete tick before grace expires -> stops cleanly without cancellation
        releaseTick.TrySetResult();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.False(observedCancel);
    }

    [Fact]
    public async Task StartAsyncTokenCancelledAfterStartup_DoesNotStopPollers() {
        int ticks = 0;
        TaskCompletionSource tick1 = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tick2 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("startup-token", _ => {
                int n = Interlocked.Increment(ref ticks);
                if(n == 1) tick1.TrySetResult();
                if(n == 2) tick2.TrySetResult();
                return ValueTask.FromResult(PollResult.Active);
            }, o => {
                o.Jitter = 0;
                o.ActiveInterval = TimeSpan.FromSeconds(2);
            }));

        using CancellationTokenSource startCts = new();
        await harness.StartAsync(startCts.Token);
        await tick1.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Cancelling StartAsync's startup timeout token must NOT stop the runner
        await startCts.CancelAsync();
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("startup-token").State == PollerState.Sleeping);

        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        await tick2.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(PollerState.Sleeping, harness.Control.GetStatus("startup-token").State);
    }

    [Fact]
    public async Task PollerLifecycle_HooksRunAndOnLostErrorDoesNotFaultShutdown() {
        List<string> events = [];
        TaskCompletionSource tick1 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller<LifecyclePoller>("lifecycle"),
            s => s.AddSingleton(new LifecycleRecorder(events, tick1)));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await tick1.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await harness.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["became", "poll", "lost-throw"], events);
        Assert.Equal(PollerState.Stopped, harness.Control.GetStatus("lifecycle").State);
    }

    [Fact]
    public async Task Shutdown_CancelActiveTickTrue_CancelsImmediately() {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddPoller("cancel-immediate", async ct => {
                started.TrySetResult();
                try {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                } catch(OperationCanceledException) {
                    canceled.TrySetResult();
                    throw;
                }
                return PollResult.Idle;
            }, o => o.CancelActiveTickOnShutdown = true));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await harness.StopAsync(TestContext.Current.CancellationToken);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    private sealed record LifecycleRecorder(List<string> Events, TaskCompletionSource Tick1);

    private sealed class LifecyclePoller(LifecycleRecorder recorder) : IPoller, IPollerLifecycle {
        public Task OnBecameLeaderAsync(IServiceProvider services, CancellationToken ct) {
            recorder.Events.Add("became");
            return Task.CompletedTask;
        }

        public ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct) {
            if(recorder.Events.Count == 1) recorder.Events.Add("poll");
            recorder.Tick1.TrySetResult();
            return ValueTask.FromResult(PollResult.Idle);
        }

        public Task OnLostLeaderAsync(CancellationToken ct) {
            recorder.Events.Add("lost-throw");
            throw new InvalidOperationException("cleanup failure");
        }
    }
}
