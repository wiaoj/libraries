using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.Preconditions.Exceptions;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Unit.Acquisition;

[Trait("Category", "Acquisition")]
public sealed class CoalescingExecutorTests {
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;
    private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConstructorValidatesLoadBalancerBeforeNullOperation(bool explicitContext) {
        var error = Assert.Throws<PrecaArgumentNullException>(() => {
            _ = explicitContext
                ? new CoalescingExecutor<int, string, string>(null!, null!, 0, TimeSpan.Zero, null!)
                : new CoalescingExecutor<int, string, string>(null!, null!, 0, TimeSpan.Zero);
        });
        Assert.Equal("loadBalancer", error.ParamName);
    }

    [Fact]
    public void ConstructorValidatesOperationBeforeContextCapacityAndTimeout() {
        var error = Assert.Throws<PrecaArgumentNullException>(() =>
            new CoalescingExecutor<int, string, string>(new CountingBalancer(), null!, 0, TimeSpan.Zero, null!));
        Assert.Equal("operation", error.ParamName);
    }

    [Fact]
    public async Task ContextFactoryExclusionsApplyOncePerSharedOperationKey() {
        EndpointId first = EndpointId.From("first"), second = EndpointId.From("second");
        EndpointPool<string> pool = new([new(first, "first-worker"), new(second, "second-worker")]);
        ILoadBalancer<string> selector = new LoadBalancer<string>(pool, new RoundRobinPolicy<string>());
        ImmutableHashSet<EndpointId> skipFirst = ImmutableHashSet.Create(first), skipSecond = ImmutableHashSet.Create(second);
        var entered = NewSignal();
        var release = NewSignal();
        int factories = 0;
        await using var executor = new CoalescingExecutor<int, string, string>(selector, async (endpoint, key, token) => {
            if(key == 1) {
                entered.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return endpoint;
        }, 2, LongTimeout, key => {
            Interlocked.Increment(ref factories);
            return new() { Excluded = key == 1 ? skipFirst : skipSecond };
        });
        var firstCall = executor.ExecuteAsync(1, Cancellation);
        try {
            await entered.Task.WaitAsync(Cancellation);
            var joined = executor.ExecuteAsync(1, Cancellation);
            var distinct = await executor.ExecuteAsync(2, Cancellation).WaitAsync(Cancellation);
            Assert.Equal("first-worker", distinct.Value);
            Assert.Equal(2, factories);
            Assert.Equal(1, pool.Endpoints[1].InFlight);
            release.TrySetResult();
            Assert.Equal("second-worker", (await firstCall.WaitAsync(Cancellation)).Value);
            Assert.Equal("second-worker", (await joined.WaitAsync(Cancellation)).Value);
            Assert.Equal(2, factories);
            Assert.Equal(first, Assert.Single(skipFirst));
            Assert.Equal(second, Assert.Single(skipSecond));
            Assert.All(pool.Endpoints, endpoint => Assert.Equal(0, endpoint.InFlight));
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task SuccessfulDefaultValueAndNullDoNotBecomeMissingResults() {
        var load = new CountingBalancer();
        await using var numbers = new CoalescingExecutor<string, string, int>(load,
            (_, _, _) => ValueTask.FromResult(0), 1, LongTimeout);
        await using var nullable = new CoalescingExecutor<string, string, string?>(load,
            (_, _, _) => ValueTask.FromResult<string?>(null), 1, LongTimeout);

        var zero = await numbers.ExecuteAsync("value", Cancellation);
        var empty = await nullable.ExecuteAsync("value", Cancellation);

        Assert.Equal(CoalescingStatus.Succeeded, zero.Status);
        Assert.Equal(0, zero.Value);
        Assert.Equal(CoalescingStatus.Succeeded, empty.Status);
        Assert.Null(empty.Value);
        Assert.Throws<InvalidOperationException>(() => default(CoalescingResult<string?>).Value);
    }

    [Fact]
    public async Task ConcurrentHundredSameAndOneDistinctKeyUseExactlyTwoLeases() {
        var load = new CountingBalancer();
        TaskCompletionSource release = NewSignal();
        TaskCompletionSource twoOperations = NewSignal();
        int calls = 0;
        await using var executor = new CoalescingExecutor<int, string, string>(load, async (endpoint, key, token) => {
            if(Interlocked.Increment(ref calls) == 2)
                twoOperations.TrySetResult();
            await release.Task.WaitAsync(token);
            return $"{endpoint}:{key}";
        }, 2, LongTimeout);
        try {
            Task<Task<CoalescingResult<string>>>[] admissions = Enumerable.Range(0, 100).Select(_ =>
                Task.Factory.StartNew(() => executor.ExecuteAsync(1, Cancellation), Cancellation,
                    TaskCreationOptions.DenyChildAttach, TaskScheduler.Default)).ToArray();
            Task<CoalescingResult<string>> different = executor.ExecuteAsync(2, Cancellation);
            Task<CoalescingResult<string>>[] same = await Task.WhenAll(admissions).WaitAsync(Cancellation);
            await twoOperations.Task.WaitAsync(Cancellation);
            Assert.Equal(2, load.InFlight);
            Assert.Equal(2, load.Acquired);
            Assert.Equal(2, calls);
            release.TrySetResult();

            CoalescingResult<string>[] results = await Task.WhenAll(same).WaitAsync(Cancellation);
            Assert.All(results, x => Assert.Equal("owned:1", x.Value));
            Assert.Equal("owned:2", (await different.WaitAsync(Cancellation)).Value);
            Assert.Equal(0, load.InFlight);
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ExistingKeyJoinsAtCapacityAndWaiterCancellationDoesNotCancelSharedWork() {
        var load = new CountingBalancer();
        TaskCompletionSource release = NewSignal();
        TaskCompletionSource<CancellationToken> started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var executor = new CoalescingExecutor<string, string, string?>(load, async (_, _, token) => {
            started.SetResult(token);
            await release.Task.WaitAsync(token);
            return null;
        }, 1, LongTimeout);
        using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        Task<CoalescingResult<string?>> first = executor.ExecuteAsync("same", caller.Token);
        CancellationToken owner = await started.Task.WaitAsync(Cancellation);
        Task<CoalescingResult<string?>> joined = executor.ExecuteAsync("same", Cancellation);
        try {
            caller.Cancel();
            var cancellation = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.Equal(caller.Token, cancellation.CancellationToken);
            Assert.False(owner.IsCancellationRequested);
            Assert.False(joined.IsCompleted);
            Assert.Equal(1, load.InFlight);
            Assert.Equal(CoalescingStatus.CapacityReached, (await executor.ExecuteAsync("different", Cancellation)).Status);
            Assert.Equal(1, load.Acquired);
            release.TrySetResult();
            var result = await joined.WaitAsync(Cancellation);
            Assert.Equal(CoalescingStatus.Succeeded, result.Status);
            Assert.Null(result.Value);
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task DistinctKeysCanCompleteIndependentlyAndEquivalenceUsesTheWholeTypedKey() {
        var load = new CountingBalancer();
        TaskCompletionSource release = NewSignal();
        var key = new WorkKey("tenant-a", 9);
        static LoadBalancingContext ContextFrom(WorkKey request) => new() { SessionKey = request.Tenant };
        await using var executor = new CoalescingExecutor<WorkKey, string, string>(load, async (_, request, token) => {
            if(request.Tenant == "tenant-a")
                await release.Task.WaitAsync(token);
            return request.Tenant;
        }, 2, LongTimeout, ContextFrom);
        Task<CoalescingResult<string>> first = executor.ExecuteAsync(key, Cancellation);
        Task<CoalescingResult<string>> join = executor.ExecuteAsync(new WorkKey("tenant-a", 9), Cancellation);
        try {
            CoalescingResult<string> second = await executor.ExecuteAsync(new WorkKey("tenant-b", 9), Cancellation).WaitAsync(Cancellation);
            Assert.Equal("tenant-b", second.Value);
            Assert.False(first.IsCompleted);
            Assert.Equal(1, load.InFlight);
            Assert.Equal(2, load.Acquired);
            Assert.Equal("tenant-b", load.LastSessionKey);
            release.TrySetResult();
            Assert.Equal("tenant-a", (await first.WaitAsync(Cancellation)).Value);
            Assert.Equal("tenant-a", (await join.WaitAsync(Cancellation)).Value);
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task FailureIsSharedAndTheNextCallCreatesNewWorkWithoutCaching() {
        var load = new CountingBalancer();
        TaskCompletionSource release = NewSignal();
        var expected = new InvalidOperationException("owned fixture failure");
        int calls = 0;
        await using var executor = new CoalescingExecutor<int, string, int>(load, async (_, _, token) => {
            int version = Interlocked.Increment(ref calls);
            if(version == 1) {
                await release.Task.WaitAsync(token);
                throw expected;
            }
            return version;
        }, 1, LongTimeout);
        Task<CoalescingResult<int>> first = executor.ExecuteAsync(9, Cancellation);
        Task<CoalescingResult<int>> joined = executor.ExecuteAsync(9, Cancellation);
        try {
            release.TrySetResult();
            Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() => first.WaitAsync(Cancellation)));
            Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() => joined.WaitAsync(Cancellation)));
            Assert.Equal(0, load.InFlight);
            Assert.Equal(2, (await executor.ExecuteAsync(9, Cancellation).WaitAsync(Cancellation)).Value);
            Assert.Equal(3, (await executor.ExecuteAsync(9, Cancellation).WaitAsync(Cancellation)).Value);
            Assert.Equal(3, load.Acquired);
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task NoEndpointAndCallerPreCancellationDoNotRunOperationOrReserveCapacity() {
        var load = new CountingBalancer();
        load.Pool.SetEnabled(CountingBalancer.Endpoint, false);
        int called = 0;
        await using var executor = new CoalescingExecutor<int, string, int>(load, (_, key, _) => {
            Interlocked.Increment(ref called);
            return ValueTask.FromResult(key);
        }, 1, LongTimeout);
        CoalescingResult<int> absent = await executor.ExecuteAsync(1, Cancellation).WaitAsync(Cancellation);
        Assert.Equal(CoalescingStatus.NoEligibleEndpoint, absent.Status);
        Assert.Throws<InvalidOperationException>(() => absent.Value);
        using CancellationTokenSource canceled = new();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executor.ExecuteAsync(2, canceled.Token));
        Assert.Equal(0, called);
        Assert.Equal(0, load.Acquired);
        Assert.True(load.Pool.SetEnabled(CountingBalancer.Endpoint, true));
        Assert.Equal(3, (await executor.ExecuteAsync(3, Cancellation)).Value);
        Assert.Equal(1, load.Acquired);
    }

    [Fact]
    public async Task WhenWorkIgnoresTimeoutAllWaitersGetTimeoutOnlyAfterItsLeaseIsReleased() {
        using var parent = new Activity("deadline-test").SetIdFormat(ActivityIdFormat.W3C).Start();
        var stopped = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var activities = new ActivityListener {
            ShouldListenTo = static source => source.Name == "Wiaoj.LoadBalancing",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.Parent.TraceId == parent.TraceId
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            ActivityStopped = activity => {
                if(activity.TraceId == parent.TraceId && activity.OperationName == "load_balancing.coalesced_work")
                    stopped.TrySetResult(activity);
            }
        };
        ActivitySource.AddActivityListener(activities);
        var load = new CountingBalancer();
        var clock = new ManualClock();
        TaskCompletionSource release = NewSignal();
        TaskCompletionSource expired = NewSignal();
        await using var executor = new CoalescingExecutor<int, string, int>(load, async (_, key, token) => {
            using var registration = token.Register(() => expired.TrySetResult());
            await release.Task;
            return key;
        }, 1, TimeSpan.FromSeconds(1), clock, static _ => default);
        Task<CoalescingResult<int>> first = executor.ExecuteAsync(1, Cancellation);
        Task<CoalescingResult<int>> joined = executor.ExecuteAsync(1, Cancellation);
        try {
            clock.Fire();
            await expired.Task.WaitAsync(Cancellation);
            Assert.False(stopped.Task.IsCompleted);
            Assert.False(first.IsCompleted);
            Assert.False(joined.IsCompleted);
            Assert.Equal(1, load.InFlight);
            Assert.Equal(CoalescingStatus.CapacityReached, (await executor.ExecuteAsync(2, Cancellation)).Status);

            release.TrySetResult();
            TimeoutException failure = await Assert.ThrowsAsync<TimeoutException>(() => first.WaitAsync(Cancellation));
            Assert.Same(failure, await Assert.ThrowsAsync<TimeoutException>(() => joined.WaitAsync(Cancellation)));
            Assert.Equal(0, load.InFlight);
            var work = await stopped.Task.WaitAsync(Cancellation);
            Assert.Equal("TimedOut", work.GetTagItem("load_balancing.outcome"));
            Assert.Equal("deadline", work.GetTagItem("load_balancing.cancellation_reason"));
            Assert.Equal("operation", work.GetTagItem("load_balancing.failure_phase"));
        } finally {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task ShutdownWinsOverAStartedTimeoutClosesAdmissionAndWaitsForOwnedLease() {
        var load = new CountingBalancer();
        var clock = new ManualClock();
        TaskCompletionSource release = NewSignal();
        TaskCompletionSource ownerCanceled = NewSignal();
        var executor = new CoalescingExecutor<int, string, int>(load, async (_, key, token) => {
            using var registration = token.Register(() => ownerCanceled.TrySetResult());
            await release.Task;
            return key;
        }, 1, TimeSpan.FromSeconds(1), clock, static _ => default);
        Task<CoalescingResult<int>> first = executor.ExecuteAsync(1, Cancellation);
        Task<CoalescingResult<int>> joined = executor.ExecuteAsync(1, Cancellation);
        try {
            clock.Fire();
            await ownerCanceled.Task.WaitAsync(Cancellation);
            Task stopping = executor.DisposeAsync().AsTask();
            Assert.Same(stopping, executor.DisposeAsync().AsTask());
            Assert.Throws<ObjectDisposedException>(() => { _ = executor.ExecuteAsync(2, Cancellation); });
            Assert.False(first.IsCompleted);
            Assert.False(stopping.IsCompleted);
            Assert.Equal(1, load.InFlight);
            release.TrySetResult();

            OperationCanceledException firstCancel = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => first.WaitAsync(Cancellation));
            OperationCanceledException secondCancel = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => joined.WaitAsync(Cancellation));
            Assert.Equal(firstCancel.CancellationToken, secondCancel.CancellationToken);
            Assert.True(firstCancel.CancellationToken.IsCancellationRequested);
            await stopping.WaitAsync(Cancellation);
            Assert.Equal(0, load.InFlight);
        } finally {
            release.TrySetResult();
            await executor.DisposeAsync().AsTask().WaitAsync(Cancellation);
        }
    }

    [Fact]
    public async Task ShutdownWinsSettlementWhileLinkedCancellationCallbacksAreBlocked() {
        using var parent = new Activity("shutdown-propagation-test").SetIdFormat(ActivityIdFormat.W3C).Start();
        var stopped = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var activities = new ActivityListener {
            ShouldListenTo = static source => source.Name == "Wiaoj.LoadBalancing",
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => options.Parent.TraceId == parent.TraceId
                ? ActivitySamplingResult.AllData : ActivitySamplingResult.None,
            ActivityStopped = activity => {
                if(activity.TraceId == parent.TraceId && activity.OperationName == "load_balancing.coalesced_work")
                    stopped.TrySetResult(activity);
            }
        };
        ActivitySource.AddActivityListener(activities);
        var load = new CountingBalancer();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = NewSignal();
        TaskCompletionSource callbackEntered = NewSignal();
        using var allowPropagation = new ManualResetEventSlim(false);
        var executor = new CoalescingExecutor<int, string, int>(load, async (_, key, token) => {
            entered.TrySetResult(token);
            await release.Task;
            return key;
        }, 1, LongTimeout);
        Task<CoalescingResult<int>> first = executor.ExecuteAsync(7, CancellationToken.None);
        CancellationToken linkedOwner = await entered.Task.WaitAsync(Cancellation);
        Task<CoalescingResult<int>> joined = executor.ExecuteAsync(7, CancellationToken.None);
        Assert.Same(first, joined);

        // Test-only access: register last so this callback blocks the pending linked-token
        // callback in CancelAsync's LIFO dispatch, without delaying the root request flag.
        var rootShutdown = (CancellationTokenSource)typeof(CoalescingExecutor<int, string, int>)
            .GetField("_shutdown", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(executor)!;
        using var blockPropagation = rootShutdown.Token.Register(() => {
            callbackEntered.TrySetResult();
            allowPropagation.Wait(Cancellation);
        });
        Task shutdown = executor.DisposeAsync().AsTask();
        try {
            await callbackEntered.Task.WaitAsync(Cancellation);
            Assert.True(rootShutdown.IsCancellationRequested);
            Assert.False(linkedOwner.IsCancellationRequested);
            Assert.False(first.IsCompleted);
            Assert.False(shutdown.IsCompleted);
            Assert.False(stopped.Task.IsCompleted);
            Assert.Equal(1, load.InFlight);
            Assert.Same(shutdown, executor.DisposeAsync().AsTask());
            Assert.Throws<ObjectDisposedException>(() => { _ = executor.ExecuteAsync(8, CancellationToken.None); });
            release.TrySetResult();

            var firstCanceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(Cancellation));
            var joinedCanceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => joined.WaitAsync(Cancellation));
            Assert.Equal(rootShutdown.Token, firstCanceled.CancellationToken);
            Assert.Equal(firstCanceled.CancellationToken, joinedCanceled.CancellationToken);
            Assert.True(firstCanceled.CancellationToken.IsCancellationRequested);
            Assert.Equal(0, load.InFlight);
            Assert.False(shutdown.IsCompleted);
            var work = await stopped.Task.WaitAsync(Cancellation);
            Assert.Equal("Stopped", work.GetTagItem("load_balancing.outcome"));
            Assert.Equal("shutdown", work.GetTagItem("load_balancing.cancellation_reason"));
        } finally {
            release.TrySetResult();
            allowPropagation.Set();
            await executor.DisposeAsync().AsTask().WaitAsync(Cancellation);
        }
        Assert.Equal(0, load.InFlight);
    }

    [Fact]
    public async Task ShutdownDoesNotRetroactivelyCancelAPublishedResult() {
        var load = new CountingBalancer();
        var executor = new CoalescingExecutor<int, string, int>(load,
            (_, key, _) => ValueTask.FromResult(key), 1, LongTimeout);
        Task<CoalescingResult<int>> published = executor.ExecuteAsync(7, Cancellation);
        Assert.Equal(7, (await published.WaitAsync(Cancellation)).Value);
        await executor.DisposeAsync().AsTask().WaitAsync(Cancellation);
        Assert.True(published.IsCompletedSuccessfully);
        Assert.Equal(7, (await published).Value);
        Assert.Equal(0, load.InFlight);
    }

    [Fact]
    public async Task CompletionAndConcurrentNewJoinersNeverOverlapLeasesForTheSameKey() {
        var load = new CountingBalancer();
        var barriers = System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource>();
        int active = 0;
        int overlapped = 0;
        await using var executor = new CoalescingExecutor<int, string, int>(load, async (_, key, token) => {
            if(Interlocked.Increment(ref active) != 1)
                Interlocked.Increment(ref overlapped);
            TaskCompletionSource release = NewSignal();
            Assert.True(barriers.Writer.TryWrite(release));
            try {
                await release.Task.WaitAsync(token);
                return key;
            } finally {
                Interlocked.Decrement(ref active);
            }
        }, 1, LongTimeout);
        // No caller token here: the exact shared task distinguishes join from a new flight.
        for(int i = 0; i < 32; i++) {
            Task<CoalescingResult<int>> old = executor.ExecuteAsync(1, CancellationToken.None);
            TaskCompletionSource prior = await barriers.Reader.ReadAsync(Cancellation);
            Task<Task<CoalescingResult<int>>> arriving = Task.Factory.StartNew(() => executor.ExecuteAsync(1, CancellationToken.None),
                Cancellation, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            prior.TrySetResult();
            Task<CoalescingResult<int>> observed = await arriving.WaitAsync(Cancellation);
            if(!ReferenceEquals(old, observed))
                (await barriers.Reader.ReadAsync(Cancellation)).TrySetResult();
            Assert.Equal(1, (await old.WaitAsync(Cancellation)).Value);
            Assert.Equal(1, (await observed.WaitAsync(Cancellation)).Value);
            Assert.Equal(0, load.InFlight);
        }
        Assert.Equal(0, overlapped);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly record struct WorkKey(string Tenant, int Item);

    private sealed class CountingBalancer : ILoadBalancer<string> {
        internal static readonly EndpointId Endpoint = EndpointId.From("test");
        private readonly LoadBalancer<string> _inner;
        private int _acquired;
        internal EndpointPool<string> Pool { get; } = new([new(Endpoint, "owned")]);
        internal int Acquired => Volatile.Read(ref _acquired);
        internal int InFlight => Assert.Single(Pool.Endpoints).InFlight;
        internal string? LastSessionKey { get; private set; }

        public CountingBalancer() => _inner = new(Pool, new RoundRobinPolicy<string>());
        public string PolicyName => _inner.PolicyName;

        public bool TryAcquire(in LoadBalancingContext context, [NotNullWhen(true)] out ILoadBalancerLease<string>? lease) {
            LastSessionKey = context.SessionKey;
            if(!_inner.TryAcquire(in context, out lease))
                return false;

            Interlocked.Increment(ref _acquired);
            return true;
        }
    }

    private sealed class ManualClock : TimeProvider {
        private OneShot? _timer;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            Assert.Equal(TimeSpan.FromSeconds(1), dueTime);
            Assert.Equal(global::System.Threading.Timeout.InfiniteTimeSpan, period);
            return _timer = new OneShot(() => callback(state));
        }

        public void Fire() => _timer!.Fire();

        private sealed class OneShot(Action action) : ITimer {
            private Action? _action = action;

            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Interlocked.Exchange(ref _action, null);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
            internal void Fire() => Interlocked.Exchange(ref _action, null)?.Invoke();
        }
    }
}
