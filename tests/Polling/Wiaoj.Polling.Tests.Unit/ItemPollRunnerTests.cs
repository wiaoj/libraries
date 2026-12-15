using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using Wiaoj.Polling.Tests.Unit.Infrastructure;

namespace Wiaoj.Polling.Tests.Unit;

public sealed class ItemPollRunnerTests {
    private sealed record JobItem(int Id, DateTimeOffset Due, string Payload = "v1");

    [Fact]
    public async Task LookAhead_DispatchesAtExactDueTime_AndDedupesAcrossOverlappingFetch() {
        List<JobItem> store = [];
        ConcurrentQueue<int> handled = new();
        int fetchCount = 0;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("jobs", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(20);
                o.LookAhead = TimeSpan.FromSeconds(40);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (_, until, limit, _) => {
                    Interlocked.Increment(ref fetchCount);
                    return Task.FromResult(store.Where(x => x.Due <= until).Take(limit).ToList());
                };
                o.Handle = (_, item, _) => {
                    handled.Enqueue(item.Id);
                    return Task.CompletedTask;
                };
            }));

        DateTimeOffset t0 = harness.Clock.GetUtcNow();
        store.Add(new JobItem(1, t0.AddSeconds(10)));
        store.Add(new JobItem(2, t0.AddSeconds(30)));
        store.Add(new JobItem(3, t0.AddSeconds(50))); // outside initial 40s LookAhead

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("jobs").State == PollerState.Sleeping
            && harness.Control.GetStatus("jobs").Items!.PendingCount == 2);

        Assert.Empty(handled);

        // Advance +10s -> item 1 due
        harness.Clock.Advance(TimeSpan.FromSeconds(10));
        await PollingTestHarness.WaitUntilAsync(() => handled.Count == 1);
        Assert.Equal([1], handled.ToArray());

        // Advance +10s (t=20s) -> RefreshEvery runs, fetches item 3 (<= 60s), item 1 still in store but filtered by _done!
        harness.Clock.Advance(TimeSpan.FromSeconds(10));
        await PollingTestHarness.WaitUntilAsync(() => Volatile.Read(ref fetchCount) >= 2);
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("jobs").State == PollerState.Sleeping);
        Assert.Equal([1], handled.ToArray());

        // Advance +10s (t=30s) -> item 2 due
        harness.Clock.Advance(TimeSpan.FromSeconds(10));
        await PollingTestHarness.WaitUntilAsync(() => handled.Count == 2);
        Assert.Equal([1, 2], handled.ToArray());

        // Advance +20s (t=50s) -> item 3 due
        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        await PollingTestHarness.WaitUntilAsync(() => handled.Count == 3);
        Assert.Equal([1, 2, 3], handled.ToArray());
    }

    [Fact]
    public async Task ClassBasedItemPoller_SharesScopeAcrossClaimHandleReschedule_AndAllowsSameTickReschedule() {
        List<string> events = [];
        int count = 0;
        TaskCompletionSource done2 = new(TaskCreationOptions.RunContinuationsAsynchronously);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem, ScopedJobPoller>("scoped-jobs", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(30);
                o.LookAhead = TimeSpan.FromSeconds(60);
            }),
            s => {
                s.AddScoped<ScopedUnitOfWork>();
                s.AddSingleton(new ScopedJobState(events, () => {
                    if(Interlocked.Increment(ref count) == 2) done2.TrySetResult();
                }));
            });

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await done2.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Same-tick reschedule ran item twice without being blocked by _done,
        // and each run used the same ScopedUnitOfWork instance across Claim -> Handle -> Reschedule.
        Assert.Equal(2, count);
        Assert.Equal(2, events.Distinct().Count());
    }

    [Fact]
    public async Task Invalidate_WhileInflight_DoesNotGetSuppressedByDoneCache() {
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondHandled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        JobItem current = new(42, default, "v1");
        List<string> handledPayloads = [];

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("inv", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(60);
                o.LookAhead = TimeSpan.FromSeconds(90);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (_, _, _, _) => Task.FromResult<List<JobItem>>([current]);
                o.Handle = async (_, item, ct) => {
                    handledPayloads.Add(item.Payload);
                    if(item.Payload == "v1") {
                        firstStarted.TrySetResult();
                        await releaseFirst.Task.WaitAsync(ct);
                    } else {
                        secondHandled.TrySetResult();
                    }
                };
            }));

        current = current with { Due = harness.Clock.GetUtcNow() };
        await harness.StartAsync(TestContext.Current.CancellationToken);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // Item updated in DB with the SAME DueAt while v1 is still inflight!
        current = current with { Payload = "v2" };
        harness.ItemControl.Invalidate("inv", 42, refresh: true);

        releaseFirst.TrySetResult();
        await secondHandled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.Equal(["v1", "v2"], handledPayloads);
    }

    [Fact]
    public async Task WakeAt_ArrivingDuringFetch_IsPreserved() {
        TaskCompletionSource fetchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource allowFetchFinish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource urgentHandled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        List<JobItem> store = [];
        int fetches = 0;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("toctou", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(60);
                o.LookAhead = TimeSpan.FromSeconds(90);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = async (_, until, _, ct) => {
                    int n = Interlocked.Increment(ref fetches);
                    if(n == 1) {
                        fetchStarted.TrySetResult();
                        await allowFetchFinish.Task.WaitAsync(ct);
                        return []; // snapshot taken before urgent item inserted
                    }
                    return store.Where(x => x.Due <= until).ToList();
                };
                o.Handle = (_, item, _) => {
                    if(item.Id == 99) urgentHandled.TrySetResult();
                    return Task.CompletedTask;
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await fetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        DateTimeOffset urgentDue = harness.Clock.GetUtcNow().AddSeconds(5);
        store.Add(new JobItem(99, urgentDue));
        harness.Control.WakeAt("toctou", urgentDue);

        allowFetchFinish.TrySetResult();
        await PollingTestHarness.WaitUntilAsync(() => harness.Control.GetStatus("toctou").State == PollerState.Sleeping);

        // Must wake at +5s (NOT wiped out to +60s!)
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await urgentHandled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MaxBatch_Backlog_UsesLowWatermarkRefillInsteadOfSpinningEverySecond() {
        DateTimeOffset baseDue = new(2025, 12, 31, 23, 59, 0, TimeSpan.Zero);
        List<JobItem> db = Enumerable.Range(1, 25)
           .Select(i => new JobItem(i, baseDue.AddTicks(i))) // deterministic heap order 1..25
           .ToList();
        int fetchCalls = 0;
        ConcurrentDictionary<int, TaskCompletionSource> gates = new();

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("backlog", o => {
                o.Jitter = 0;
                o.ShutdownGracePeriod = TimeSpan.Zero;
                o.RefreshEvery = TimeSpan.FromSeconds(60);
                o.LookAhead = TimeSpan.FromSeconds(90);
                o.MaxBatch = 10;       // lowWatermark = Min(9, Max(2*2, 10/4=2)) = 4
                o.MaxConcurrency = 2;
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (_, until, limit, _) => {
                    Interlocked.Increment(ref fetchCalls);
                    lock(db) return Task.FromResult(db.Where(x => x.Due <= until).Take(limit).ToList());
                };
                o.Handle = async (_, item, ct) => {
                    TaskCompletionSource tcs = gates.GetOrAdd(item.Id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
                    await tcs.Task.WaitAsync(ct);
                    lock(db) db.RemoveAll(x => x.Id == item.Id);
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("backlog").State == PollerState.Sleeping
            && harness.Control.GetStatus("backlog").Items!.InflightCount == 2);

        Assert.Equal(1, Volatile.Read(ref fetchCalls));

        // Advance 10 seconds while workers are busy with saturated heap -> should NOT hammer DB every 1s
        for(int i = 0; i < 10; i++) {
            harness.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        Assert.Equal(1, Volatile.Read(ref fetchCalls));

        // Drain items until _map drops to lowWatermark (4) -> triggers refill
        for(int id = 1; id <= 6; id++) {
            await PollingTestHarness.WaitUntilAsync(() => gates.ContainsKey(id));
            gates[id].TrySetResult();
        }

        await PollingTestHarness.WaitUntilAsync(() => Volatile.Read(ref fetchCalls) >= 2);
    }

    [Fact]
    public async Task Invalidate_DuringFetch_SkipsStaleFetchedRow() {
        TaskCompletionSource fetchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource allowFetchFinish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool handled = false;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("inv-fetch", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(60);
                o.LookAhead = TimeSpan.FromSeconds(90);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = async (sp, _, _, ct) => {
                    fetchStarted.TrySetResult();
                    await allowFetchFinish.Task.WaitAsync(ct);
                    // Simulates stale snapshot read before delete
                    return [new JobItem(5, sp.GetRequiredService<TimeProvider>().GetUtcNow())];
                };
                o.Handle = (_, _, _) => {
                    handled = true;
                    return Task.CompletedTask;
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await fetchStarted.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        harness.ItemControl.Invalidate("inv-fetch", 5, refresh: false);
        allowFetchFinish.TrySetResult();

        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("inv-fetch").State == PollerState.Sleeping);

        Assert.False(handled);
        var empty = harness.Control.GetStatus("inv-fetch");
        var (name, _, _, _, _, _, _, _, _, _) = empty;
        Assert.Equal("inv-fetch", name);
        Assert.Equal(new ItemPollStatus(0, 0), empty.Items);
        Assert.Null(empty.Admission);
    }

    [Fact]
    public async Task Claim_ReturnsFalse_SkipsHandleAndReschedule() {
        TaskCompletionSource claimDone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool handled = false;
        bool rescheduled = false;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("claim-skip", o => {
                o.Jitter = 0;
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (sp, _, _, _) =>
                    Task.FromResult<List<JobItem>>([new JobItem(1, sp.GetRequiredService<TimeProvider>().GetUtcNow())]);
                o.Claim = (_, _, _) => {
                    claimDone.TrySetResult();
                    return Task.FromResult(false);
                };
                o.Handle = (_, _, _) => { handled = true; return Task.CompletedTask; };
                o.Reschedule = (_, item, _) => { rescheduled = true; return Task.FromResult<JobItem?>(item); };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await claimDone.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("claim-skip").State == PollerState.Sleeping
            && harness.Control.GetStatus("claim-skip").Items!.InflightCount == 0);

        Assert.False(handled);
        Assert.False(rescheduled);
    }

    [Fact]
    public async Task NextDue_And_Reconcile_SkipFetchAndRemoveDeletedItems() {
        DateTimeOffset t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset? nextDue = t0.AddSeconds(10);
        List<JobItem> store = [new JobItem(1, t0.AddSeconds(10))];
        int nextDueCalls = 0;
        int fetchCalls = 0;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("next-due", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(20);
                o.LookAhead = TimeSpan.FromSeconds(40);
                o.MaxIdleCheck = TimeSpan.FromSeconds(15);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.NextDue = (_, _) => {
                    Interlocked.Increment(ref nextDueCalls);
                    return Task.FromResult(nextDue);
                };
                o.Fetch = (_, until, limit, _) => {
                    Interlocked.Increment(ref fetchCalls);
                    lock(store) return Task.FromResult(store.Where(x => x.Due <= until).Take(limit).ToList());
                };
                o.Handle = (_, _, _) => Task.CompletedTask;
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("next-due").State == PollerState.Sleeping
            && harness.Control.GetStatus("next-due").Items!.PendingCount == 1);
        Assert.Equal(1, Volatile.Read(ref fetchCalls));

        // Item 1 removed; earliest item is now beyond LookAhead -> must reconcile heap without calling Fetch
        lock(store) store.Clear();
        nextDue = t0.AddSeconds(120);
        harness.Control.Wake("next-due");

        await PollingTestHarness.WaitUntilAsync(() => Volatile.Read(ref nextDueCalls) >= 2);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("next-due").State == PollerState.Sleeping
            && harness.Control.GetStatus("next-due").Items!.PendingCount == 0);
        Assert.Equal(1, Volatile.Read(ref fetchCalls));

        // Queue becomes completely empty -> MaxIdleCheck runs NextDue without Fetch
        nextDue = null;
        harness.Clock.Advance(TimeSpan.FromSeconds(15));
        await PollingTestHarness.WaitUntilAsync(() => Volatile.Read(ref nextDueCalls) >= 3);
        Assert.Equal(1, Volatile.Read(ref fetchCalls));
    }

    [Fact]
    public async Task HandleFailure_DoesNotCacheDone_AndRetriesOnNextRefresh() {
        int attempts = 0;
        TaskCompletionSource attempt1Failed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource attempt2Succeeded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTimeOffset due = new(2025, 12, 31, 23, 59, 0, TimeSpan.Zero);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("item-retry", o => {
                o.Jitter = 0;
                o.RefreshEvery = TimeSpan.FromSeconds(10);
                o.LookAhead = TimeSpan.FromSeconds(20);
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (_, _, _, _) => Task.FromResult<List<JobItem>>([new JobItem(1, due)]);
                o.Handle = (_, _, _) => {
                    int n = Interlocked.Increment(ref attempts);
                    if(n == 1) {
                        attempt1Failed.TrySetResult();
                        throw new InvalidOperationException("transient item error");
                    }
                    attempt2Succeeded.TrySetResult();
                    return Task.CompletedTask;
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await attempt1Failed.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() =>
            harness.Control.GetStatus("item-retry").State == PollerState.Sleeping
            && harness.Control.GetStatus("item-retry").Items!.InflightCount == 0);

        harness.Clock.Advance(TimeSpan.FromSeconds(10));
        await attempt2Succeeded.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MaxConcurrency_LimitsConcurrentHandlers() {
        DateTimeOffset due = new(2025, 12, 31, 23, 59, 0, TimeSpan.Zero);
        List<JobItem> store = Enumerable.Range(1, 5).Select(i => new JobItem(i, due.AddTicks(i))).ToList();
        ConcurrentDictionary<int, TaskCompletionSource> gates = new();
        int active = 0;
        int maxObserved = 0;
        int completed = 0;

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("conc", o => {
                o.Jitter = 0;
                o.MaxConcurrency = 2;
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (_, _, _, _) => {
                    lock(store) return Task.FromResult(store.ToList());
                };
                o.Handle = async (_, item, ct) => {
                    int cur = Interlocked.Increment(ref active);
                    int prev;
                    do {
                        prev = Volatile.Read(ref maxObserved);
                        if(cur <= prev) break;
                    } while(Interlocked.CompareExchange(ref maxObserved, cur, prev) != prev);

                    try {
                        TaskCompletionSource tcs = gates.GetOrAdd(item.Id, _ => new(TaskCreationOptions.RunContinuationsAsynchronously));
                        await tcs.Task.WaitAsync(ct);
                    } finally {
                        Interlocked.Decrement(ref active);
                        lock(store) store.RemoveAll(x => x.Id == item.Id);
                        Interlocked.Increment(ref completed);
                    }
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => gates.Count == 2);
        Assert.Equal(2, Volatile.Read(ref maxObserved));

        for(int id = 1; id <= 5; id++) {
            await PollingTestHarness.WaitUntilAsync(() => gates.ContainsKey(id));
            gates[id].TrySetResult();
        }

        await PollingTestHarness.WaitUntilAsync(() => Volatile.Read(ref completed) == 5);
        Assert.Equal(2, Volatile.Read(ref maxObserved));
    }

    [Fact]
    public async Task GracefulShutdown_WhenGracePeriodExpires_CancelsRunningItem() {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DateTimeOffset due = new(2025, 12, 31, 23, 59, 0, TimeSpan.Zero);
        TimeSpan grace = TimeSpan.FromSeconds(5);

        await using PollingTestHarness harness = PollingTestHarness.Create(p =>
            p.AddItemPoller<JobItem>("item-grace-expire", o => {
                o.Jitter = 0;
                o.ShutdownGracePeriod = grace;
                o.DueAt = x => x.Due;
                o.Key = x => x.Id;
                o.Fetch = (_, _, _, _) => Task.FromResult<List<JobItem>>([new JobItem(1, due)]);
                o.Handle = async (_, _, ct) => {
                    started.TrySetResult();
                    try {
                        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    } catch(OperationCanceledException) {
                        canceled.TrySetResult();
                        throw;
                    }
                };
            }));

        await harness.StartAsync(TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        // The scheduler may still register a normal sleep after the item starts.
        // Only the timer for the shutdown grace period makes it safe to advance.
        long beforeStop = harness.Clock.TimerCount(grace);
        Task stopTask = harness.StopAsync(TestContext.Current.CancellationToken);
        await PollingTestHarness.WaitUntilAsync(() => harness.Clock.TimerCount(grace) > beforeStop);

        Assert.False(stopTask.IsCompleted);

        harness.Clock.Advance(grace);
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        await stopTask.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
    }

    private sealed class ScopedUnitOfWork {
        public string Id { get; } = Guid.NewGuid().ToString("N");
    }

    private sealed record ScopedJobState(List<string> ScopeIds, Action OnHandled) {
        private int _runs;
        public int IncrementRuns() {
            return Interlocked.Increment(ref _runs);
        }
    }

    private sealed class ScopedJobPoller(ScopedUnitOfWork uow, ScopedJobState state, TimeProvider clock)
        : IItemPoller<JobItem>, IClaimsItems<JobItem>, IReschedulesItems<JobItem>, IHasNextDue {

        private string? _claimedScopeId;

        public static DateTimeOffset DueAt(JobItem item) {
            return item.Due;
        }

        public static object KeyOf(JobItem item) {
            return item.Id;
        }

        public Task<DateTimeOffset?> NextDueAsync(CancellationToken ct) {
            return Task.FromResult<DateTimeOffset?>(clock.GetUtcNow());
        }

        public Task<List<JobItem>> FetchAsync(DateTimeOffset until, int limit, CancellationToken ct) {
            return Task.FromResult<List<JobItem>>([new JobItem(1, clock.GetUtcNow())]);
        }

        public Task<bool> ClaimAsync(JobItem item, CancellationToken ct) {
            _claimedScopeId = uow.Id;
            return Task.FromResult(true);
        }

        public Task HandleAsync(JobItem item, CancellationToken ct) {
            Assert.Equal(_claimedScopeId, uow.Id);
            state.ScopeIds.Add(uow.Id);
            state.OnHandled();
            return Task.CompletedTask;
        }

        public Task<JobItem?> RescheduleAsync(JobItem item, CancellationToken ct) {
            Assert.Equal(_claimedScopeId, uow.Id);
            return Task.FromResult(state.IncrementRuns() == 1 ? item : null);
        }
    }
}
