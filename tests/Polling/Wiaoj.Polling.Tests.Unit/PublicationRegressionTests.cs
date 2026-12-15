using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class PublicationRegressionTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LeaseDeadlineStopsTicksEvenWhenRenewalIsLate(bool cooperativeFailure) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var renewalStarted = Signal();
        var tickStarted = Signal();
        var released = Signal();
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lease = new FakeLeaderElector.FakeLease(() => released.TrySetResult()) {
            OnRenew = _ => {
                renewalStarted.TrySetResult();
                return new(pending.Task);
            },
        };
        int acquired = 0;
        var elector = new FakeLeaderElector {
            CustomAcquire = (_, _, _) => Task.FromResult<ILeaderLease?>(
                Interlocked.Increment(ref acquired) == 1 ? lease : null),
        };

        await using var h = PollingTestHarness.Create(p => {
            p.UseLeaderElector(elector);
            p.AddPoller("lease-deadline", async token => {
                tickStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return PollResult.Idle;
            }, o => o.Leader("lease-deadline", TimeSpan.FromMilliseconds(300)));
        });
        await h.StartAsync(ct);
        try {
            await tickStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            await h.Clock.WaitForNewTimerAsync(0, ct);
            long beforeRenew = h.Clock.TimerCreatedCount;
            h.Clock.Advance(TimeSpan.FromMilliseconds(100));
            await renewalStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            await h.Clock.WaitForNewTimerAsync(beforeRenew, ct);
            if(!cooperativeFailure) h.Clock.JumpUtc(TimeSpan.FromHours(-2));

            if(cooperativeFailure) {
                h.Clock.Advance(TimeSpan.FromMilliseconds(120));
                long beforeRetry = h.Clock.TimerCreatedCount;
                pending.SetException(new IOException("Temporary lease-store failure"));
                await h.Clock.WaitForNewTimerAsync(beforeRetry, ct);
                h.Clock.Advance(TimeSpan.FromMilliseconds(20));
            } else {
                h.Clock.Advance(TimeSpan.FromMilliseconds(140));
            }

            await released.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            Assert.True(lease.IsDisposed);
        } finally {
            pending.TrySetResult(true);
        }
    }

    [Fact]
    public async Task HostStopReturnsAtDeadlineWhenWakeSourceDoesNotObserveCancellation() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var wake = new BlockingWakeSource();
        await using var h = PollingTestHarness.Create(
            static _ => { },
            services => services.AddSingleton<IWakeSource>(wake));
        await h.StartAsync(ct);
        try {
            await wake.Started.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            using var deadline = new CancellationTokenSource();
            Task shutdown = h.StopAsync(deadline.Token);
            Assert.False(shutdown.IsCompleted);
            deadline.Cancel();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(2), ct);
        } finally {
            wake.Finish.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostDeadlineCancelsActiveWorkWithInfiniteShutdownGrace(bool itemMode) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var started = Signal();
        var cancelled = Signal();
        var finish = Signal();
        await using var h = PollingTestHarness.Create(p => {
            if(itemMode) {
                p.AddItemPoller<Item>("active-item", o => {
                    o.DueAt = item => item.Due;
                    o.Key = item => item.Id;
                    o.Fetch = (_, _, _, _) => Task.FromResult(new List<Item> { new(1, DateTimeOffset.UnixEpoch) });
                    o.Handle = (_, _, token) => HoldActiveWorkAsync(token);
                    o.ShutdownGracePeriod = Timeout.InfiniteTimeSpan;
                });
            } else {
                p.AddPoller("active-tick", async token => {
                    await HoldActiveWorkAsync(token);
                    return PollResult.Idle;
                }, o => {
                    o.CancelActiveTickOnShutdown = false;
                    o.ShutdownGracePeriod = Timeout.InfiniteTimeSpan;
                });
            }
        });
        await h.StartAsync(ct);
        try {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
            using var deadline = new CancellationTokenSource();
            Task shutdown = h.StopAsync(deadline.Token);
            Assert.False(shutdown.IsCompleted);
            Assert.False(cancelled.Task.IsCompleted);
            deadline.Cancel();
            await shutdown.WaitAsync(TimeSpan.FromSeconds(2), ct);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        } finally {
            finish.TrySetResult();
        }

        async Task HoldActiveWorkAsync(CancellationToken token) {
            using var registration = token.Register(() => cancelled.TrySetResult());
            started.TrySetResult();
            await finish.Task;
        }
    }

    [Fact]
    public async Task OversizedFetchIsRejectedBeforeHandlingAnyItem() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int handled = 0;
        await using var h = PollingTestHarness.Create(p => p.AddItemPoller<Item>("oversized", o => {
            o.MaxBatch = 2;
            o.DueAt = i => i.Due;
            o.Key = i => i.Id;
            o.Fetch = (_, _, _, _) => Task.FromResult(new List<Item> {
                new(1, DateTimeOffset.UnixEpoch), new(2, DateTimeOffset.UnixEpoch), new(3, DateTimeOffset.UnixEpoch)
            });
            o.Handle = (_, _, _) => {
                Interlocked.Increment(ref handled);
                return Task.CompletedTask;
            };
        }));
        await h.StartAsync(ct);
        await PollingTestHarness.WaitUntilAsync(() =>
            h.Control.GetStatus("oversized").LastError is not null || Volatile.Read(ref handled) > 0);
        Assert.Equal(0, Volatile.Read(ref handled));
        Assert.Contains("MaxBatch", h.Control.GetStatus("oversized").LastError);
        Assert.Equal(0, h.Control.GetStatus("oversized").Items!.PendingCount);
    }

    [Fact]
    public async Task FullOverlappingFetchKeepsEarliestItemsWithinCapacity() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var handled = new System.Collections.Concurrent.ConcurrentQueue<int>();
        DateTimeOffset now = default;
        int reads = 0;
        await using var h = PollingTestHarness.Create(p => p.AddItemPoller<Item>("bounded", o => {
            o.MaxBatch = 2;
            o.DueAt = i => i.Due;
            o.Key = i => i.Id;
            o.Fetch = (_, _, _, _) => Task.FromResult(Interlocked.Increment(ref reads) == 1
                ? new List<Item> { new(3, now.AddSeconds(40)), new(4, now.AddSeconds(50)) }
                : new List<Item> { new(1, now.AddSeconds(10)), new(2, now.AddSeconds(20)) });
            o.Handle = (_, i, _) => {
                handled.Enqueue(i.Id);
                return Task.CompletedTask;
            };
        }));
        now = h.Clock.GetUtcNow();
        await h.StartAsync(ct);
        await PollingTestHarness.WaitUntilAsync(() => h.Control.GetStatus("bounded").Items!.PendingCount == 2 &&
            h.Clock.TimerCreatedCount >= 1);
        long timer = h.Clock.TimerCreatedCount;
        h.Control.Wake("bounded");
        await h.Clock.WaitForNewTimerAsync(timer, ct);
        Assert.Equal(2, Volatile.Read(ref reads));
        Assert.Equal(2, h.Control.GetStatus("bounded").Items!.PendingCount);
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        await PollingTestHarness.WaitUntilAsync(() => !handled.IsEmpty);
        Assert.Equal(new[] { 1 }, handled.ToArray());
    }

    [Fact]
    public async Task CombinedCapacityDefersDurableRowsUntilHandlerCompletes() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var rows = new System.Collections.Concurrent.ConcurrentDictionary<int, Item>();
        for(int id = 0; id < 32; id++) rows[id] = new(id, DateTimeOffset.UnixEpoch);
        int reads = 0, largest = 0;
        var finish = Signal();
        await using var h = PollingTestHarness.Create(p => p.AddItemPoller<Item>("capacity", o => {
            o.Capacity = 3;
            o.MaxConcurrency = 1;
            o.Key = i => i.Id;
            o.DueAt = i => i.Due;
            o.Fetch = (_, _, limit, _) => {
                Interlocked.Increment(ref reads);
                largest = Math.Max(largest, limit);
                return Task.FromResult(rows.Values.OrderBy(i => i.Id).Take(limit).ToList());
            };
            o.Handle = async (sp, item, token) => {
                await finish.Task.WaitAsync(token);
                rows.TryRemove(item.Id, out _);
            };
        }));
        await h.StartAsync(ct);
        try {
            await PollingTestHarness.WaitUntilAsync(() => h.Control.GetStatus("capacity").Items!.InflightCount == 1);
            for(int j = 0; j < 10000; j++) h.Control.Wake("capacity");
            await PollingTestHarness.WaitUntilAsync(() => h.Control.GetStatus("capacity").Admission!.DeferredPolls > 0);
            var status = h.Control.GetStatus("capacity").Admission!;
            Assert.Equal(3, status.Pending + status.Inflight + status.Reserved);
            Assert.Equal(1, Volatile.Read(ref reads));
            Assert.Equal(3, largest);
        } finally {
            finish.TrySetResult();
        }
        await PollingTestHarness.WaitUntilAsync(() => rows.IsEmpty);
    }

    [Fact]
    public async Task InvalidationOverflowDiscardsStalePageAndRefetchesWithinCapacity() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var fetching = Signal();
        var release = Signal();
        var handled = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;
        await using var h = PollingTestHarness.Create(p => p.AddItemPoller<Item>("capacity", o => {
            o.Capacity = 2;
            o.RefreshEvery = TimeSpan.FromSeconds(30);
            o.Jitter = 0;
            o.Key = i => i.Id;
            o.DueAt = i => i.Due;
            o.Fetch = async (_, _, limit, token) => {
                Assert.InRange(limit, 1, 2);
                if(Interlocked.Increment(ref reads) == 1) {
                    fetching.TrySetResult();
                    await release.Task.WaitAsync(token);
                    return [new(10, DateTimeOffset.UnixEpoch)];
                }
                return [new(20, DateTimeOffset.UnixEpoch)];
            };
            o.Handle = (_, item, _) => {
                handled.TrySetResult(item.Id);
                return Task.CompletedTask;
            };
        }));
        await h.StartAsync(ct);
        await fetching.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
        Assert.Equal(2, h.Control.GetStatus("capacity").Admission!.Reserved);
        for(int key = 0; key < 100; key++) h.ItemControl.Invalidate("capacity", key + 100);
        release.TrySetResult();
        await PollingTestHarness.WaitUntilAsync(() => h.Control.GetStatus("capacity").State == PollerState.Sleeping);
        Assert.False(handled.Task.IsCompleted);
        Assert.Equal(0, h.Control.GetStatus("capacity").Admission!.Reserved);
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(20, await handled.Task.WaitAsync(TimeSpan.FromSeconds(2), ct));
    }

    private sealed record Item(int Id, DateTimeOffset Due);

    private sealed class BlockingWakeSource : IWakeSource {
        public TaskCompletionSource Started { get; } = Signal();
        public TaskCompletionSource Finish { get; } = Signal();

        public Task RunAsync(IPollingControl control, CancellationToken ct) {
            Started.TrySetResult();
            return Finish.Task;
        }
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
