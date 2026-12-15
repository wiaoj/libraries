using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Wiaoj.Polling.Internal;

/// <summary>
/// Two-level item runner:
/// - Slow path: refreshes the look-ahead window from the backing store every <c>RefreshEvery</c>.
/// - Fast path: buffers items in an in-memory min-heap and runs Claim -> Handle -> Reschedule when due.
/// Items are never claimed during prefetch; claiming occurs only when due.
/// </summary>
internal sealed class ItemPollRunner<T> : PollRunner where T : class {
    private sealed class Entry {
        public required object Key { get; init; }
        public T? Item { get; set; }
        public required long DueTicks { get; init; }
        public bool Canceled { get; set; }
    }

    private readonly ItemPollOptions<T> _o;
    private readonly IServiceScopeFactory _scopes;

    private readonly Lock _lock = new();
    private readonly PriorityQueue<Entry, long> _heap = new();
    private readonly Dictionary<object, Entry> _map = [];
    private readonly HashSet<object> _inflight = [];
    private readonly Dictionary<object, bool> _inflightInvalidated = [];
    private readonly HashSet<object> _invalidatedDuringFetch = [];
    private bool _isFetching;
    private readonly HashSet<Task> _runningTasks = [];

    // Recently completed items: (processed DueTicks, completion timestamp).
    // Filters out stale rows returned by a Fetch that raced with the completion DB commit.
    private readonly Dictionary<object, (long Due, long At)> _done = [];

    private readonly SemaphoreSlim _gate;
    private readonly CancellationTokenSource _handlerCts = new();

    private long _nextRefreshTicks = long.MinValue;
    private long _forceAtTicks = long.MaxValue;
    private int _forceRefresh;
    private bool _truncated;
    private int _reserved;
    private int _lastLimit;
    private long _deferred;
    private bool _discardPage;
    private bool _awaitingSpace;

    protected override (ItemPollStatus Items, ItemAdmissionStatus? Admission) ItemStatusSnapshot() {
        lock(_lock) {
            ItemPollStatus items = new(_map.Count, _inflight.Count);
            if(_o.Capacity is null) return (items, null);
            long oldest = PeekDueTicks();
            return (items, new(items.PendingCount, items.InflightCount, _reserved, _lastLimit, _deferred,
                TimeSpan.FromTicks(Math.Max(0, Now.UtcTicks - oldest)), _heap.Count));
        }
    }

    public ItemPollRunner(string name, ItemPollOptions<T> options, PollingContext context)
        : base(name, options, context) {
        _o = options;
        _scopes = context.Services.GetRequiredService<IServiceScopeFactory>();
        _gate = new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency);

        if(options.LeaderKey is not null && options.Claim is null) {
            Logger.LogWarning(
                "'{Poller}': LeaderKey is configured without Claim. During leadership failover or transient lock loss, " +
                "the same item may execute on two instances. Configure Claim (conditional UPDATE) for critical workloads.", name);
        }
    }

    protected override (int? HeapCount, int? InflightCount) GetItemCounts() {
        lock(_lock) return (_map.Count, _inflight.Count);
    }

    protected override void OnWake() {
        Interlocked.Exchange(ref _forceRefresh, 1);
    }

    protected override void OnWakeAt(DateTimeOffset at) {
        long t = at.UtcTicks;
        long cur;
        do {
            cur = Volatile.Read(ref _forceAtTicks);
            if(cur <= t) return;
        } while(Interlocked.CompareExchange(ref _forceAtTicks, t, cur) != cur);
    }

    protected override Task OnReleasingLeadershipAsync(bool leadershipLost, CancellationToken hostShutdownToken) {
        return DrainRunningTasksAsync(cancelImmediately: leadershipLost, hostShutdownToken);
    }

    protected override Task OnLeadershipLostAsync() {
        lock(_lock) {
            ClearQueueLocked();
            _done.Clear();
            _inflightInvalidated.Clear();
            _invalidatedDuringFetch.Clear();
            _isFetching = false;
            _reserved = 0;
            _truncated = false;
        }
        Interlocked.Exchange(ref _forceRefresh, 0);
        Volatile.Write(ref _nextRefreshTicks, long.MinValue);
        Volatile.Write(ref _forceAtTicks, long.MaxValue);
        return Task.CompletedTask;
    }

    internal override void Invalidate(object key, bool refresh) {
        lock(_lock) {
            if(_map.Remove(key, out Entry? e)) CancelEntryLocked(e);
            _done.Remove(key);
            if(_isFetching) {
                if(_o.Capacity is int bound && _invalidatedDuringFetch.Count >= bound)
                    _discardPage = true; // Retain no unbounded invalidation log.
                else _invalidatedDuringFetch.Add(key);
            }
            if(_awaitingSpace && refresh) _awaitingSpace = false;
            if(_inflight.Contains(key)) {
                _inflightInvalidated.TryGetValue(key, out bool prevRefresh);
                _inflightInvalidated[key] = prevRefresh || refresh;
            }
            CompactHeapIfNeededLocked();
        }
        if(refresh) Wake();
    }

    // ---- tick ----

    protected override async Task<PollResult> TickAsync(CancellationToken ct) {
        long nowTicks = Now.UtcTicks;

        bool refresh = Interlocked.Exchange(ref _forceRefresh, 0) == 1
                       || nowTicks >= Volatile.Read(ref _nextRefreshTicks);

        long forceAt = Volatile.Read(ref _forceAtTicks);
        if(forceAt <= nowTicks) {
            Interlocked.CompareExchange(ref _forceAtTicks, long.MaxValue, forceAt);
            refresh = true;
        }

        if(refresh) await RefreshAsync(ct).ConfigureAwait(false);

        bool drained = DispatchDue(ct);

        if(Volatile.Read(ref _forceRefresh) == 1)
            return PollResult.Busy;

        long next = Math.Min(Volatile.Read(ref _nextRefreshTicks), Volatile.Read(ref _forceAtTicks));
        if(drained) {
            next = Math.Min(next, PeekDueTicks());
        } else if(_gate.CurrentCount > 0) {
            return PollResult.Busy;
        }

        if(next <= Now.UtcTicks) return PollResult.Busy;
        if(next >= DateTimeOffset.MaxValue.UtcTicks) return PollResult.NextAt(Now + _o.RefreshEvery);
        return PollResult.NextAt(new DateTimeOffset(next, TimeSpan.Zero));
    }

    // ---- slow path: backing store window ----

    private async Task RefreshAsync(CancellationToken ct) {
        DateTimeOffset now = Now;
        DateTimeOffset until = now + _o.LookAhead;
        long untilTicks = until.UtcTicks;

        // Clear wake hints up to `until` before querying the store so hints arriving during the query are preserved.
        ClearRefreshHintsUpTo(untilTicks);

        int limit = _o.MaxBatch;
        lock(_lock) {
            if(_o.Capacity is int capacity) {
                limit = Math.Min(limit, capacity - _map.Count - _inflight.Count);
                _lastLimit = limit;
                if(limit == 0) {
                    _awaitingSpace = true;
                    _deferred++;
                    Volatile.Write(ref _nextRefreshTicks, (now + _o.RefreshEvery).UtcTicks);
                    return;
                }
                _awaitingSpace = false;
            }
        }
        await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
        IServiceProvider sp = scope.ServiceProvider;

        if(_o.NextDue is { } nextDue) {
            DateTimeOffset? next = await nextDue(sp, ct).ConfigureAwait(false);

            if(next is null) {
                lock(_lock) {
                    ClearQueueLocked();
                    _truncated = false;
                }
                Volatile.Write(ref _nextRefreshTicks, (Now + _o.MaxIdleCheck).UtcTicks);
                return;
            }

            if(next.Value > until) {
                lock(_lock) {
                    ReconcileUpToLocked(untilTicks, keepKeys: null);
                    CompactHeapIfNeededLocked();
                    _truncated = false;
                }

                DateTimeOffset at = next.Value - _o.RefreshEvery;
                DateTimeOffset cap = Now + _o.MaxIdleCheck;
                Volatile.Write(ref _nextRefreshTicks, (at < cap ? at : cap).UtcTicks);
                return;
            }
        }

        List<T> rows;
        lock(_lock) {
            _isFetching = true;
            _discardPage = false;
            _reserved = limit;
            if(_o.Capacity.HasValue) _done.Clear(); // Only completions racing this snapshot need a fence.
            _invalidatedDuringFetch.Clear();
        }

        try {
            rows = await _o.Fetch!(sp, until, limit, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if(rows.Count > limit) {
                throw new InvalidOperationException($"'{Name}': Fetch returned {rows.Count} items, exceeding MaxBatch admission limit ({limit}).");
            }
        } catch {
            lock(_lock) {
                _isFetching = false;
                _reserved = 0;
                _invalidatedDuringFetch.Clear();
            }
            throw;
        }

        long lastDue = now.UtcTicks;
        int mapCountAfter;
        bool truncated = rows.Count >= limit;
        lock(_lock) {
            _isFetching = false;
            _reserved = 0;
            try {
                if(_discardPage) {
                    Volatile.Write(ref _nextRefreshTicks, (Now + _o.RefreshEvery).UtcTicks);
                    return;
                }
                PruneDoneLocked(now);

                HashSet<object>? fetchedKeys = rows.Count < limit ? new(rows.Count) : null;

                foreach(T row in rows) {
                    object key = _o.Key!(row)
                        ?? throw new InvalidOperationException($"'{Name}': Key delegate returned null for an item.");
                    long due = _o.DueAt!(row).UtcTicks;
                    if(due > lastDue) lastDue = due;
                    fetchedKeys?.Add(key);

                    // Fetch sürerken bu key invalidate edildiyse bayat anlık görüntüyü heap'e alma.
                    if(_invalidatedDuringFetch.Contains(key)) continue;

                    truncated |= !AddLocked(row, key, due);
                }

                if(fetchedKeys is not null)
                    ReconcileUpToLocked(untilTicks, fetchedKeys);

                CompactHeapIfNeededLocked();
                _truncated = truncated;
                if(_o.Capacity is int capacity && _map.Count + _inflight.Count >= capacity)
                    _awaitingSpace = true;
                mapCountAfter = _map.Count;
            } finally {
                _invalidatedDuringFetch.Clear();
            }
        }

        DateTimeOffset postFetchNow = Now;
        long regular = (postFetchNow + _o.RefreshEvery).UtcTicks;
        if(truncated) {
            Logger.LogDebug("'{Poller}' reached the look-ahead buffer limit ({Max}).", Name, _o.MaxBatch);

            long soon;
            if(mapCountAfter <= GetLowWatermark()) {
                long candidate = Math.Min(regular, lastDue);
                soon = Math.Max(candidate, (postFetchNow + TimeSpan.FromSeconds(1)).UtcTicks);
            } else {
                soon = lastDue > postFetchNow.UtcTicks ? Math.Min(regular, lastDue) : regular;
            }
            Volatile.Write(ref _nextRefreshTicks, soon);
        } else {
            Volatile.Write(ref _nextRefreshTicks, regular);
        }
    }

    // ---- fast path: in-memory min-heap ----

    private bool DispatchDue(CancellationToken ct) {
        while(!ct.IsCancellationRequested) {
            if(PeekDueTicks() > Now.UtcTicks) return true;
            if(!_gate.Wait(0, ct)) return false;

            Entry? due = null;
            lock(_lock) {
                long nowTicks = Now.UtcTicks;
                while(_heap.TryPeek(out Entry? top, out long priority)) {
                    if(top.Canceled) { _heap.Dequeue(); continue; }
                    if(priority <= nowTicks) {
                        _heap.Dequeue();
                        _map.Remove(top.Key);
                        _inflight.Add(top.Key);
                        due = top;

                        if(_truncated && _map.Count <= GetLowWatermark()) {
                            _truncated = false;
                            Interlocked.Exchange(ref _forceRefresh, 1);
                        }
                    }
                    break;
                }
            }

            if(due is null) {
                _gate.Release();
                return true;
            }

            StartItem(due);
        }

        return false;
    }

    private void StartItem(Entry due) {
        Task task = RunItemAsync(due, _handlerCts.Token);
        lock(_lock) _runningTasks.Add(task);

        _ = task.ContinueWith(static (t, state) => {
            ItemPollRunner<T> self = (ItemPollRunner<T>)state!;
            lock(self._lock) self._runningTasks.Remove(t);
        }, this, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task RunItemAsync(Entry e, CancellationToken shutdownToken) {
        using CancellationTokenSource itemCts = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, LeadershipToken);
        CancellationToken ct = itemCts.Token;
        T item = e.Item!;
        T? next = null;
        object? nextKey = null;
        long nextDue = 0;
        bool done = false;

        using Activity? activity = Metrics.StartItemActivity(Name, e.Key);
        try {
            await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
            IServiceProvider sp = scope.ServiceProvider;

            ct.ThrowIfCancellationRequested();
            if(_o.Claim is { } claim && !await claim(sp, item, ct).ConfigureAwait(false)) {
                Logger.LogDebug("'{Poller}' skipped item claim (key: {Key}); stale or claimed by another instance.", Name, e.Key);
                Metrics.RecordItemClaimSkipped(Name);
                done = true;
                return;
            }

            ct.ThrowIfCancellationRequested();
            await _o.Handle!(sp, item, ct).ConfigureAwait(false);
            Metrics.RecordItemDispatched(Name);
            done = true;

            if(_o.Reschedule is { } reschedule) {
                next = await reschedule(sp, item, ct).ConfigureAwait(false);
                if(next is not null) {
                    nextKey = _o.Key!(next)
                        ?? throw new InvalidOperationException($"'{Name}': Key delegate returned null for a rescheduled item.");
                    nextDue = _o.DueAt!(next).UtcTicks;
                }
            }
        } catch(OperationCanceledException) when(ct.IsCancellationRequested) {
            // Handler cancelled on shutdown or leadership loss.
        } catch(Exception ex) {
            Metrics.RecordItemFailed(Name);
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            Logger.LogError(ex, "'{Poller}' failed to process item (key: {Key}); will retry on next refresh if still due.",
                Name, e.Key);
        } finally {
            bool refreshAfterInflight = false;
            lock(_lock) {
                _inflight.Remove(e.Key);
                bool invalidated = _inflightInvalidated.Remove(e.Key, out refreshAfterInflight);

                bool sameTickReschedule = !ct.IsCancellationRequested
                    && next is not null
                    && nextKey is not null
                    && nextKey.Equals(e.Key)
                    && nextDue == e.DueTicks;

                if(done && !invalidated && !sameTickReschedule && (!_o.Capacity.HasValue || _isFetching))
                    _done[e.Key] = (e.DueTicks, Now.UtcTicks);

                if(!ct.IsCancellationRequested && !invalidated && next is not null && nextKey is not null
                   && nextDue <= (Now + _o.LookAhead).UtcTicks) {
                    // A speculative occurrence must never consume the final opportunity
                    // to discover a durable row. The source owns the persisted reschedule.
                    if(_o.Capacity is int cap && _map.Count + _inflight.Count + _reserved >= cap - 1)
                        refreshAfterInflight = true;
                    else
                        _truncated |= !AddLocked(next, nextKey, nextDue);
                    CompactHeapIfNeededLocked();
                }
                if(_awaitingSpace && _o.Capacity is int capacity && _map.Count + _inflight.Count < capacity) {
                    _awaitingSpace = false;
                    refreshAfterInflight = true;
                }
            }
            if(refreshAfterInflight)
                Interlocked.Exchange(ref _forceRefresh, 1);
            _gate.Release();
            Poke();
        }
    }

    // ---- helpers ----

    private int GetLowWatermark() {
        return Math.Min(_o.MaxBatch - 1, Math.Max(_o.MaxConcurrency * 2, _o.MaxBatch / 4));
    }

    private void ClearRefreshHintsUpTo(long untilTicks) {
        long cur = Volatile.Read(ref _forceAtTicks);
        while(cur <= untilTicks) {
            long prev = Interlocked.CompareExchange(ref _forceAtTicks, long.MaxValue, cur);
            if(prev == cur) break;
            cur = prev;
        }
        ClearWakeHintsUpTo(untilTicks);
    }

    private bool AddLocked(T item, object key, long dueTicks) {
        if(_inflight.Contains(key)) return true;
        if(_done.TryGetValue(key, out (long Due, long At) d) && d.Due == dueTicks) return true;

        bool truncated = false;
        if(_map.TryGetValue(key, out Entry? old)) {
            if(old.DueTicks == dueTicks) { old.Item = item; return true; }
            CancelEntryLocked(old);
        } else if(_o.Capacity is int capacity) {
            if(_map.Count + _inflight.Count >= capacity) return false;
        } else if(_map.Count >= _o.MaxBatch) {
            // This is a cache of durable rows, not storage. At capacity, prefer earlier work.
            // Normally Fetch is ordered and the current store page removes the need to evict.
            Entry? latest = null;
            foreach(Entry existing in _map.Values) {
                if(latest is null || existing.DueTicks > latest.DueTicks) latest = existing;
            }
            if(latest is null || dueTicks >= latest.DueTicks) return false;
            CancelEntryLocked(latest);
            _map.Remove(latest.Key);
            truncated = true;
        }

        Entry e = new() { Key = key, Item = item, DueTicks = dueTicks };
        _map[key] = e;
        _heap.Enqueue(e, dueTicks);
        return !truncated;
    }

    private void ReconcileUpToLocked(long untilTicks, HashSet<object>? keepKeys) {
        List<object>? stale = null;
        foreach(KeyValuePair<object, Entry> kv in _map) {
            if(kv.Value.DueTicks <= untilTicks && (keepKeys is null || !keepKeys.Contains(kv.Key))) {
                CancelEntryLocked(kv.Value);
                (stale ??= []).Add(kv.Key);
            }
        }
        if(stale is null) return;
        foreach(object k in stale) _map.Remove(k);
    }

    private void PruneDoneLocked(DateTimeOffset now) {
        if(_done.Count == 0) return;

        long cutoff = (now - _o.LookAhead - _o.RefreshEvery).UtcTicks;
        List<object>? stale = null;
        foreach(KeyValuePair<object, (long Due, long At)> kv in _done) {
            if(kv.Value.At < cutoff) (stale ??= []).Add(kv.Key);
        }
        if(stale is null) return;
        foreach(object k in stale) _done.Remove(k);
    }

    private static void CancelEntryLocked(Entry e) {
        e.Canceled = true;
        e.Item = null;
    }

    private void CompactHeapIfNeededLocked() {
        if(_heap.Count <= _map.Count * 2 + 64) return;
        _heap.Clear();
        foreach(Entry e in _map.Values)
            _heap.Enqueue(e, e.DueTicks);
    }

    private long PeekDueTicks() {
        lock(_lock) {
            while(_heap.TryPeek(out Entry? top, out long priority)) {
                if(top.Canceled) { _heap.Dequeue(); continue; }
                return priority;
            }
            return long.MaxValue;
        }
    }

    private void ClearQueueLocked() {
        foreach(Entry e in _map.Values) CancelEntryLocked(e);
        _map.Clear();
        _heap.Clear();
    }

    protected override async Task OnStopAsync(CancellationToken hostShutdownToken) {
        await DrainRunningTasksAsync(cancelImmediately: false, hostShutdownToken).ConfigureAwait(false);

        bool allCompleted;
        lock(_lock) allCompleted = _runningTasks.Count == 0;
        if(allCompleted) {
            _handlerCts.Dispose();
            _gate.Dispose();
        }
    }

    private async Task DrainRunningTasksAsync(bool cancelImmediately, CancellationToken hostShutdownToken) {
        Task[] running;
        lock(_lock) running = [.. _runningTasks];

        if(running.Length == 0) return;

        Task all = Task.WhenAll(running);

        if(cancelImmediately) {
            await AwaitUnwindAsync(all, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return;
        }

        if(Options.ShutdownGracePeriod == TimeSpan.Zero) {
            await CancelAndAwaitUnwindAsync(all, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        } else {
            try {
                await all.WaitAsync(Options.ShutdownGracePeriod, TimeProvider, hostShutdownToken).ConfigureAwait(false);
            } catch(TimeoutException) {
                Logger.LogWarning("'{Poller}' still has running items at shutdown (grace period expired); cancelling handlers.", Name);
                await CancelAndAwaitUnwindAsync(all, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            } catch(OperationCanceledException) when(hostShutdownToken.IsCancellationRequested) {
                Logger.LogWarning("'{Poller}' host ShutdownTimeout reached; cancelling running items.", Name);
                await CancelAndAwaitUnwindAsync(all, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
        }
    }

    private async Task CancelAndAwaitUnwindAsync(Task all, TimeSpan unwindWindow) {
        await _handlerCts.CancelAsync().ConfigureAwait(false);
        await AwaitUnwindAsync(all, unwindWindow).ConfigureAwait(false);
    }

    private async Task AwaitUnwindAsync(Task all, TimeSpan unwindWindow) {
        try {
            await all.WaitAsync(unwindWindow, TimeProvider).ConfigureAwait(false);
        } catch(TimeoutException) {
            Logger.LogWarning("'{Poller}' cancelled items did not unwind within {Window}.", Name, unwindWindow);
        } catch {
            // Tasks completed/faulted/cancelled.
        }
    }
}
