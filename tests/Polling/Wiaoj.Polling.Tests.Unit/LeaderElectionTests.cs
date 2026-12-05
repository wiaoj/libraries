using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class LeaderElectionTests {
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaseReleaseFailure_DoesNotFaultShutdownOrPreventReelection(bool shutdown) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        const string name = "release-failure";
        var backoff = TimeSpan.FromSeconds(2);
        var firstTick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recoveredTick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstLease = new FakeLeaderElector.FakeLease(() => { }) {
            DisposeError = new TimeoutException("Lock store unavailable during release"),
        };
        var recoveryLease = new FakeLeaderElector.FakeLease(() => { });
        int acquisitions = 0;
        var elector = new FakeLeaderElector {
            CustomAcquire = (_, _, _) => Task.FromResult<ILeaderLease?>(
                Interlocked.Increment(ref acquisitions) == 1 ? firstLease : recoveryLease),
        };

        await using var harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller(name, async token => {
                (Volatile.Read(ref acquisitions) == 1 ? firstTick : recoveredTick).TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return PollResult.Idle;
            }, o => {
                o.Jitter = 0;
                o.ErrorBackoff = backoff;
                o.Leader("lock:release-failure", TimeSpan.FromSeconds(30));
            });
        });

        await harness.StartAsync(ct);
        await firstTick.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        if(!shutdown) {
            long beforeRelease = harness.Clock.TimerCreatedCount;
            firstLease.TriggerLockLost();
            await PollingTestHarness.WaitUntilAsync(() =>
                !harness.Control.GetStatus(name).IsLeader &&
                harness.Control.GetStatus(name).State is PollerState.WaitingLeadership or PollerState.Faulted);
            var waiting = harness.Control.GetStatus(name);
            Assert.Equal(PollerState.WaitingLeadership, waiting.State);
            Assert.Equal(firstLease.DisposeError.Message, waiting.LastError);
            Assert.Equal(1, Volatile.Read(ref acquisitions));
            await harness.Clock.WaitForNewTimerAsync(beforeRelease, ct);
            harness.Clock.Advance(backoff);
            await recoveredTick.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.True(harness.Control.GetStatus(name).IsLeader);
            Assert.Null(harness.Control.GetStatus(name).LastError);
        }

        await harness.StopAsync(ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
        Assert.True(firstLease.IsDisposed);
        Assert.Equal(shutdown ? 1 : 2, Volatile.Read(ref acquisitions));
        var stopped = harness.Control.GetStatus(name);
        Assert.Equal(PollerState.Stopped, stopped.State);
        Assert.False(stopped.IsLeader);
    }

    [Fact]
    public async Task RenewHungPastDeadline_RelinquishesLeadershipBeforeTtlExpires() {
        FakeLeaderElector elector = new();
        TaskCompletionSource firstRenewStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource becameLeader = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource lostLeader = new(TaskCreationOptions.RunContinuationsAsynchronously);

        int acquireCount = 0;
        FakeLeaderElector.FakeLease? firstLease = null;

        elector.CustomAcquire = (_, _, _) => {
            int n = Interlocked.Increment(ref acquireCount);
            if(n == 1) {
                firstLease = new FakeLeaderElector.FakeLease(() => lostLeader.TrySetResult()) {
                    OnRenew = async ct => {
                        firstRenewStarted.TrySetResult();
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct); // hangs until timeoutCts cancels!
                        return true;
                    }
                };
                return Task.FromResult<ILeaderLease?>(firstLease);
            }
            return Task.FromResult<ILeaderLease?>(null);
        };

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller<LeaderTrackingPoller>("leader-test", o => {
                o.Jitter = 0;
                o.Leader("lock:1", TimeSpan.FromSeconds(15)); // interval = 5s, safeDeadline = 12s
                o.FollowerRetry = TimeSpan.FromSeconds(30);
            });
        }, s => {
            s.AddSingleton(elector);
            s.AddSingleton(new LeaderCallbacks(becameLeader, null));
        });

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await becameLeader.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("leader-test").State == PollerState.Sleeping
            && harness.Clock.TimerCreatedCount >= 2);

        long beforeRenewCall = harness.Clock.TimerCreatedCount;

        // Advance 5s -> RenewAsync starts and hangs
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await firstRenewStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await harness.Clock.WaitForNewTimerAsync(beforeRenewCall, TestContext.Current.CancellationToken);

        // Advance another 7s (total 12s == 4/5 of 15s TTL) -> call timeout fires and lease is released BEFORE 15s TTL!
        harness.Clock.Advance(TimeSpan.FromSeconds(7));
        await lostLeader.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(firstLease!.IsDisposed);
    }

    [Fact]
    public async Task LockLostToken_ImmediatelyCancelsActiveTick() {
        FakeLeaderElector elector = new();
        TaskCompletionSource tickStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource tickCanceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeLeaderElector.FakeLease? activeLease = null;

        elector.CustomAcquire = (_, _, _) => {
            if(activeLease is null) {
                activeLease = new FakeLeaderElector.FakeLease(() => { });
                return Task.FromResult<ILeaderLease?>(activeLease);
            }
            return Task.FromResult<ILeaderLease?>(null);
        };

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller("lock-lost", async ct => {
                tickStarted.TrySetResult();
                try {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                } catch(OperationCanceledException) {
                    tickCanceled.TrySetResult();
                    throw;
                }
                return PollResult.Idle;
            }, o => {
                o.Jitter = 0;
                o.Leader("lock:2", TimeSpan.FromSeconds(15));
                o.CancelActiveTickOnShutdown = false;
            });
        }, s => s.AddSingleton(elector));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await tickStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        activeLease!.TriggerLockLost();
        await tickCanceled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => !harness.Control.GetStatus("lock-lost").IsLeader);
    }

    [Fact]
    public async Task ItemPoller_GracefulShutdown_HoldsDistributedLeaseUntilItemsDrain() {
        FakeLeaderElector elector = new();
        TaskCompletionSource itemStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseItem = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeLeaderElector.FakeLease? activeLease = null;

        elector.CustomAcquire = (_, _, _) => {
            activeLease = new FakeLeaderElector.FakeLease(() => { });
            return Task.FromResult<ILeaderLease?>(activeLease);
        };

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddItemPoller<Item>("drain-leader", o => {
                o.Jitter = 0;
                o.Leader("lock:items", TimeSpan.FromSeconds(15));
                o.ShutdownGracePeriod = TimeSpan.FromSeconds(5);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (sp, _, _, _) => Task.FromResult<List<Item>>([
                    new Item(1, sp.GetRequiredService<TimeProvider>().GetUtcNow())
                ]);
                o.Handle = async (_, _, ct) => {
                    itemStarted.TrySetResult();
                    await releaseItem.Task.WaitAsync(ct);
                };
            });
        }, s => s.AddSingleton(elector));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await itemStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Task stopTask = harness.StopAsync(TestContext.Current.CancellationToken);
        await Task.Delay(30, TestContext.Current.CancellationToken);

        // Lease MUST still be held while inflight item drains during grace period!
        Assert.False(activeLease!.IsDisposed);
        Assert.False(stopTask.IsCompleted);

        releaseItem.TrySetResult();
        await stopTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(activeLease.IsDisposed);
    }

    [Fact]
    public async Task OnBecameLeaderFailure_DoesNotResetConsecutiveErrors() {
        TimeSpan errorBackoff = TimeSpan.FromSeconds(2);
        FakeLeaderElector elector = new();
        int attempts = 0;
        TaskCompletionSource fail2 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller<FailingInitPoller>("init-fail", o => {
                o.Jitter = 0;
                o.Leader("lock:init", TimeSpan.FromSeconds(15));
                o.ErrorBackoff = errorBackoff;
                o.MaxErrorBackoff = TimeSpan.FromSeconds(10);
            });
        }, s => {
            s.AddSingleton<ILeaderElector>(elector);
            s.AddSingleton(new InitFailureState(() => {
                if(Interlocked.Increment(ref attempts) == 2) fail2.TrySetResult();
            }));
        });

        long firstRetryTimerCount = harness.Clock.TimerCount(errorBackoff);
        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("init-fail").ConsecutiveErrors == 1);

        // The observable error count precedes lease cleanup and timer registration.
        await harness.Clock.WaitForNewTimerAsync(errorBackoff, firstRetryTimerCount, TestContext.Current.CancellationToken);
        harness.Clock.Advance(errorBackoff);
        await fail2.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("init-fail").ConsecutiveErrors == 2);
    }

    [Fact]
    public async Task TwoInstances_CompeteForLeadership_FollowerTakesOverWhenLeaderStops() {
        FakeLeaderElector sharedElector = new();

        await using PollingTestHarness nodeA = PollingTestHarness.Create(p => {
            p.UseLeaderElector(sharedElector);
            p.AddPoller("cluster", _ => ValueTask.FromResult(PollResult.Idle), o => {
                o.Jitter = 0;
                o.Leader("lock:cluster", TimeSpan.FromSeconds(15));
                o.FollowerRetry = TimeSpan.FromSeconds(2);
            });
        });

        await using PollingTestHarness nodeB = PollingTestHarness.Create(p => {
            p.UseLeaderElector(sharedElector);
            p.AddPoller("cluster", _ => ValueTask.FromResult(PollResult.Idle), o => {
                o.Jitter = 0;
                o.Leader("lock:cluster", TimeSpan.FromSeconds(15));
                o.FollowerRetry = TimeSpan.FromSeconds(2);
            });
        });

        await nodeA.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => nodeA.Control.GetStatus("cluster").IsLeader);

        await nodeB.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            nodeB.Control.GetStatus("cluster").State == PollerState.WaitingLeadership
            && !nodeB.Control.GetStatus("cluster").IsLeader);

        await nodeA.StopAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => nodeB.Clock.TimerCreatedCount >= 1);
        nodeB.Clock.Advance(TimeSpan.FromSeconds(2));

        await PollingTestHarness.WaitUntilAsync(() => nodeB.Control.GetStatus("cluster").IsLeader);
    }

    [Fact]
    public async Task RenewAsync_TransientError_RetriesAndKeepsLeadership() {
        FakeLeaderElector elector = new();
        int renewAttempts = 0;
        TaskCompletionSource firstRenewFailed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource retrySucceeded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeLeaderElector.FakeLease? lease = null;

        elector.CustomAcquire = (_, _, _) => {
            lease = new FakeLeaderElector.FakeLease(() => { }) {
                OnRenew = _ => {
                    int n = Interlocked.Increment(ref renewAttempts);
                    if(n == 1) {
                        firstRenewFailed.TrySetResult();
                        throw new TimeoutException("transient network blip");
                    }
                    retrySucceeded.TrySetResult();
                    return ValueTask.FromResult(true);
                }
            };
            return Task.FromResult<ILeaderLease?>(lease);
        };

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller("transient-renew", _ => ValueTask.FromResult(PollResult.Idle), o => {
                o.Jitter = 0;
                o.IdleMin = TimeSpan.FromMinutes(10);
                o.MaxSleep = TimeSpan.FromMinutes(10);
                o.Leader("lock:transient", TimeSpan.FromSeconds(15)); // interval=5s, retry=5/3s
            });
        });

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("transient-renew").IsLeader
            && harness.Clock.TimerCreatedCount >= 2);

        long beforeFirstRenew = harness.Clock.TimerCreatedCount;
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await firstRenewFailed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // +1: timeoutCts timer, +2: retry Task.Delay(~1.67s) timer
        await harness.Clock.WaitForNewTimerAsync(beforeFirstRenew + 1, TestContext.Current.CancellationToken);

        // Retry timer is ~1.67s -> advancing 2s triggers attempt #2
        harness.Clock.Advance(TimeSpan.FromSeconds(2));
        await retrySucceeded.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.True(harness.Control.GetStatus("transient-renew").IsLeader);
        Assert.False(lease!.IsDisposed);
    }

    [Fact]
    public async Task RenewAsync_ReturnsFalse_RelinquishesLeadership() {
        FakeLeaderElector elector = new();
        TaskCompletionSource lost = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakeLeaderElector.FakeLease? lease = null;

        elector.CustomAcquire = (_, _, _) => {
            if(lease is null) {
                lease = new FakeLeaderElector.FakeLease(() => lost.TrySetResult()) {
                    OnRenew = _ => ValueTask.FromResult(false)
                };
                return Task.FromResult<ILeaderLease?>(lease);
            }
            return Task.FromResult<ILeaderLease?>(null);
        };

        await using PollingTestHarness harness = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller("renew-false", _ => ValueTask.FromResult(PollResult.Idle), o => {
                o.Jitter = 0;
                o.Leader("lock:false", TimeSpan.FromSeconds(15));
                o.FollowerRetry = TimeSpan.FromSeconds(30);
            });
        });

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("renew-false").IsLeader
            && harness.Clock.TimerCreatedCount >= 2);

        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await lost.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(lease!.IsDisposed);
    }

    private sealed record Item(int Id, DateTimeOffset Due);
    private sealed record LeaderCallbacks(TaskCompletionSource Became, TaskCompletionSource? Lost);
    private sealed record InitFailureState(Action OnAttempt);

    private sealed class LeaderTrackingPoller(LeaderCallbacks cb) : IPoller, IPollerLifecycle {
        public Task OnBecameLeaderAsync(IServiceProvider services, CancellationToken ct) {
            cb.Became.TrySetResult();
            return Task.CompletedTask;
        }

        public ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct) {
            return ValueTask.FromResult(PollResult.Idle);
        }

        public Task OnLostLeaderAsync(CancellationToken ct) {
            cb.Lost?.TrySetResult();
            return Task.CompletedTask;
        }
    }

    private sealed class FailingInitPoller(InitFailureState state) : IPoller, IPollerLifecycle {
        public Task OnBecameLeaderAsync(IServiceProvider services, CancellationToken ct) {
            state.OnAttempt();
            throw new InvalidOperationException("init down");
        }

        public ValueTask<PollResult> PollAsync(IServiceProvider services, CancellationToken ct) {
            return ValueTask.FromResult(PollResult.Idle);
        }
    }
}
