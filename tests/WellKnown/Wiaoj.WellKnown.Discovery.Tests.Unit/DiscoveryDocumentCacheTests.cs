using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.WellKnown.Discovery.Tests.Unit;

public sealed class DiscoveryDocumentCacheTests {
    private static readonly Uri Key = new("https://metadata.example.test/config");
    private static readonly TimeSpan Freshness = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Simultaneous_cold_and_stale_candidates_fetch_only_once(bool stale) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int iteration = 0; iteration < 50; iteration++) {
            var cache = new DiscoveryDocumentCache(new(), TimeProvider.System);
            if(stale) {
                await cache.GetAsync(Key, _ => Task.FromResult((new object(), Freshness)), null, ct);
            }

            using var beforePublication = new YieldGate();
            using var simultaneous = new Barrier(2);
            TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int fetches = 0;
            object result = new();
            async Task<(object, TimeSpan)> Fetch(CancellationToken _) {
                Interlocked.Increment(ref fetches);
                await release.Task.ConfigureAwait(false);
                return (result, Freshness);
            }

            Task<Task<object>> Start() => Task.Factory.StartNew(() => {
                Assert.True(simultaneous.SignalAndWait(TimeSpan.FromSeconds(5), ct));
                SynchronizationContext.SetSynchronizationContext(beforePublication);
                try {
                    return cache.GetAsync(Key, Fetch, stale ? TimeSpan.Zero : null, ct);
                } finally {
                    SynchronizationContext.SetSynchronizationContext(null);
                }
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);

            var first = Start();
            var second = Start();
            Task<object>[] lookups;
            try {
                lookups = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10), ct);
            } finally {
                release.TrySetResult();
            }
            foreach(object document in await Task.WhenAll(lookups).WaitAsync(TimeSpan.FromSeconds(10), ct)) {
                Assert.Same(result, document);
            }
            await beforePublication.DrainAsync(ct);
            Assert.Equal(1, Volatile.Read(ref fetches));
        }
    }

    [Fact]
    public async Task Same_url_is_cached_separately_for_different_document_types() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        DiscoveryDocumentCache cache = new(new OAuthDiscoveryOptions(), TimeProvider.System);
        Version version = new(1, 2);
        string config = await cache.GetAsync(Key, _ => Task.FromResult(("configuration", Freshness)), null, ct);
        Version distinct = await cache.GetAsync(Key, _ => Task.FromResult((version, Freshness)), null, ct);

        Assert.Equal("configuration", config);
        Assert.Same(version, distinct);
        Assert.Equal(2, cache.Count);
        Assert.Equal(config, await cache.GetAsync<string>(Key, _ => throw new InvalidOperationException("Type was already cached."), null, ct));
        Assert.Same(version, await cache.GetAsync<Version>(Key, _ => throw new InvalidOperationException("Type was already cached."), null, ct));
    }

    [Fact]
    public async Task Eviction_prefers_expired_documents_and_leaves_pending_fetches_alone() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider();
        var cache = new DiscoveryDocumentCache(new() { MaxCachedDocuments = 2 }, clock);
        Uri pendingUrl = new(Key, "/pending");
        Uri expiredUrl = new(Key, "/expires");
        Uri newestUrl = new(Key, "/newest");
        object oldest = new();
        object pendingDocument = new();
        object newest = new();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<(object, TimeSpan)> FetchPending(CancellationToken _) {
            await release.Task.ConfigureAwait(false);
            return (pendingDocument, Freshness);
        }

        Task<object> pending = cache.GetAsync(pendingUrl, FetchPending, null, ct);
        try {
            await cache.GetAsync(Key, _ => Task.FromResult((oldest, Freshness)), null, ct);
            clock.Advance(TimeSpan.FromSeconds(1));
            await cache.GetAsync(expiredUrl, _ => Task.FromResult((new object(), TimeSpan.FromSeconds(1))), null, ct);
            clock.Advance(TimeSpan.FromSeconds(2));
            await cache.GetAsync(newestUrl, _ => Task.FromResult((newest, Freshness)), null, ct);

            Assert.False(pending.IsCompleted);
            Assert.Equal(3, cache.Count); // Two retained entries and the pending fetch.
            Assert.Same(oldest, await cache.GetAsync<object>(Key, _ => throw new InvalidOperationException("Oldest fresh document should survive expiry-first eviction."), null, ct));
            Assert.Same(newest, await cache.GetAsync<object>(newestUrl, _ => throw new InvalidOperationException("Newest document should still be cached."), null, ct));
            clock.Advance(TimeSpan.FromSeconds(1));
        }
        finally {
            release.TrySetResult();
        }

        Assert.Same(pendingDocument, await pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Equal(2, cache.Count);
        Assert.Same(newest, await cache.GetAsync<object>(newestUrl, _ => throw new InvalidOperationException("Newest document should survive oldest-first eviction."), null, ct));
        Assert.Same(pendingDocument, await cache.GetAsync<object>(pendingUrl, _ => throw new InvalidOperationException("The completed document should be cached."), null, ct));
    }

    private sealed class ManualTimeProvider : TimeProvider {
        private DateTimeOffset _now = DateTimeOffset.UnixEpoch;

        public void Advance(TimeSpan amount) => this._now += amount;

        public override DateTimeOffset GetUtcNow() => this._now;
    }

    [Fact]
    public async Task Settled_burst_returns_to_the_retained_document_limit() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var cache = new DiscoveryDocumentCache(new() { MaxCachedDocuments = 2 }, TimeProvider.System);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(object, TimeSpan)> Fetch(CancellationToken _) {
            await release.Task.ConfigureAwait(false);
            return (new object(), Freshness);
        }

        Task<object>[] lookups = [.. Enumerable.Range(0, 8)
            .Select(index => cache.GetAsync(new Uri(Key, $"/{index}"), Fetch, null, ct))];
        release.SetResult();
        await Task.WhenAll(lookups).WaitAsync(TimeSpan.FromSeconds(5), ct);

        Assert.Equal(2, cache.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Last_waiter_cancellation_does_not_leave_faulted_or_no_store_entry(bool faulted) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var cache = new DiscoveryDocumentCache(new(), TimeProvider.System);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<(object, TimeSpan)> Fetch(CancellationToken sharedToken) {
            Assert.True(sharedToken.CanBeCanceled);
            Assert.NotEqual(caller.Token, sharedToken);
            entered.SetResult();
            await release.Task.ConfigureAwait(false);
            if(faulted) {
                throw new InvalidOperationException("Controlled failure");
            }
            return (new object(), TimeSpan.Zero);
        }

        Task<object> lookup = cache.GetAsync(Key, Fetch, null, caller.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
        release.SetResult();

        // No second waiter is allowed to run cleanup on behalf of the shared fetch.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        try {
            while(cache.Count != 0) {
                await Task.Delay(10, timeout.Token);
            }
        } catch(OperationCanceledException) when(!ct.IsCancellationRequested) { }
        Assert.Equal(0, cache.Count);

        object replacement = new();
        Assert.Same(replacement, await cache.GetAsync(Key, _ => Task.FromResult((replacement, Freshness)), null, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Clearing_during_a_fetch_does_not_remove_or_overwrite_the_new_entry(bool oldCacheable) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var cache = new DiscoveryDocumentCache(new(), TimeProvider.System);
        TaskCompletionSource<(object, TimeSpan)> old = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<object> first = cache.GetAsync(Key, _ => old.Task, null, ct);

        cache.Clear();
        object replacement = new();
        Assert.Same(replacement, await cache.GetAsync(Key, _ => Task.FromResult((replacement, Freshness)), null, ct));

        object oldDocument = new();
        old.SetResult((oldDocument, oldCacheable ? Freshness : TimeSpan.Zero));
        Assert.Same(oldDocument, await first.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Same(replacement, await cache.GetAsync<object>(Key, _ => throw new InvalidOperationException("Must stay cached"), null, ct));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public async Task A_timed_out_noncooperative_fetch_does_not_free_its_slot_or_publish_a_late_document() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new();
        TimeSpan budget = TimeSpan.FromSeconds(1);
        var cache = new DiscoveryDocumentCache(new() { MaxConcurrentRefreshes = 1, RefreshTimeout = budget }, clock);
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int fetches = 0;
        async Task<(object, TimeSpan)> Fetch(CancellationToken sharedToken) {
            using CancellationTokenRegistration registration = sharedToken.Register(() => cancelled.TrySetResult());
            Interlocked.Increment(ref fetches);
            started.SetResult();
            await release.Task.ConfigureAwait(false);
            return (new object(), Freshness); // Deliberately returns after the shared deadline.
        }

        Task<object> pending = cache.GetAsync(Key, Fetch, null, ct);
        try {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            clock.Advance(budget);

            OAuthDiscoveryException timeout = await Assert.ThrowsAsync<OAuthDiscoveryException>(
                () => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Equal(OAuthDiscoveryFailure.RefreshTimedOut, timeout.Failure);
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);

            OAuthDiscoveryException sameKey = await Assert.ThrowsAsync<OAuthDiscoveryException>(
                () => cache.GetAsync(Key, Fetch, null, ct));
            Assert.Equal(OAuthDiscoveryFailure.RefreshTimedOut, sameKey.Failure);
            OAuthDiscoveryException distinctKey = await Assert.ThrowsAsync<OAuthDiscoveryException>(
                () => cache.GetAsync(new Uri(Key, "/other"), Fetch, null, ct));
            Assert.Equal(OAuthDiscoveryFailure.RefreshSaturated, distinctKey.Failure);
            Assert.Equal(1, Volatile.Read(ref fetches));
        }
        finally { release.TrySetResult(); }

        using CancellationTokenSource drained = CancellationTokenSource.CreateLinkedTokenSource(ct);
        drained.CancelAfter(TimeSpan.FromSeconds(5));
        while(cache.Count != 0) await Task.Delay(5, drained.Token);
        object fresh = new();
        Assert.Same(fresh, await cache.GetAsync(Key, _ => Task.FromResult((fresh, Freshness)), null, ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_late_failure_or_cancellation_is_a_timeout_before_the_timer_callback(bool cancelled) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var clock = new SkewedTimestampProvider();
        TimeSpan budget = TimeSpan.FromHours(1);
        var cache = new DiscoveryDocumentCache(new() { MaxConcurrentRefreshes = 1, RefreshTimeout = budget }, clock);
        var terminal = new TaskCompletionSource<(object, TimeSpan)>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<object> pending = cache.GetAsync(Key, _ => {
            entered.SetResult();
            return terminal.Task;
        }, null, ct);

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        clock.AdvanceTimestamp(budget);
        if(cancelled) terminal.SetCanceled();
        else terminal.SetException(new InvalidOperationException("Controlled late transport failure."));

        OAuthDiscoveryException timeout = await Assert.ThrowsAsync<OAuthDiscoveryException>(
            () => pending.WaitAsync(TimeSpan.FromSeconds(5), ct));
        Assert.Equal(OAuthDiscoveryFailure.RefreshTimedOut, timeout.Failure);
        if(cancelled) Assert.IsAssignableFrom<OperationCanceledException>(timeout.InnerException);
        else Assert.IsType<InvalidOperationException>(timeout.InnerException);

        Assert.Equal(0, cache.Count);
        object next = new();
        Assert.Same(next, await cache.GetAsync(Key, _ => Task.FromResult((next, Freshness)), null, ct));
    }

    private sealed class SkewedTimestampProvider : TimeProvider {
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Volatile.Read(ref this._timestamp);

        // The inherited timer tracks real time, so advancing timestamps does not fire it.
        public void AdvanceTimestamp(TimeSpan delta) => Interlocked.Add(ref this._timestamp, delta.Ticks);
    }

    // Force the old Task.Yield-before-publication path to make both candidates
    // before either can publish. A cache that does not yield here never enters this gate.
    private sealed class YieldGate : SynchronizationContext, IDisposable {
        private readonly Barrier _bothPosts = new(2);
        private readonly System.Collections.Concurrent.ConcurrentQueue<Task> _pending = new();

        public override void Post(SendOrPostCallback callback, object? state) {
            Assert.True(this._bothPosts.SignalAndWait(TimeSpan.FromSeconds(5)));
            this._pending.Enqueue(Task.Run(() => callback(state), TestContext.Current.CancellationToken));
        }

        public Task DrainAsync(CancellationToken ct) =>
            Task.WhenAll(this._pending).WaitAsync(TimeSpan.FromSeconds(5), ct);

        public void Dispose() => this._bothPosts.Dispose();
    }
}
