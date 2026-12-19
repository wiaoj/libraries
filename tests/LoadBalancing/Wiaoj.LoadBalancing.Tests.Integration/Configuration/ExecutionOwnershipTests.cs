using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.LoadBalancing.Policies;
using Wiaoj.LoadBalancing.RateLimiting;
using Wiaoj.RateLimiting;
using Xunit;

namespace Wiaoj.LoadBalancing.Tests.Integration.Configuration;

[Trait("Category", "Configuration")]
public sealed class ExecutionOwnershipTests {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TestGuard = TimeSpan.FromSeconds(5);
    private static readonly LoadBalancingAttemptId Attempt = new("operation");
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OneAdmissionOneWorkOneRealObservationAndOneReleaseInOrder() {
        ConcurrentQueue<string> events = new();
        var clock = new ControlledClock();
        var lease = new Lease(events);
        var selector = new Selector((context, attempt, _) => {
            events.Enqueue("admission");
            Assert.Equal("affinity", context.SessionKey);
            Assert.Equal(Attempt, attempt);
            Assert.Equal(Deadline, clock.Due);
            return Grant(lease);
        });
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var result = await executor.ExecuteOnceAsync(new() { SessionKey = "affinity" }, Attempt, Deadline, (endpoint, _) => {
            events.Enqueue("work");
            Assert.Equal("worker", endpoint);
            return ValueTask.FromResult(new LoadBalancingWorkResult<int>(503, EndpointObservation.BackendFailure));
        }, Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, result.Status);
        Assert.Equal(503, result.Value);
        Assert.Equal(1, selector.Calls);
        Assert.Equal(1, clock.Created);
        Assert.Equal(["admission", "work", "BackendFailure", "release"], events.ToArray());
    }

    [Theory]
    [InlineData(EndpointLeaseRejectionReason.Busy)]
    [InlineData(EndpointLeaseRejectionReason.NoEligibleEndpoint)]
    [InlineData(EndpointLeaseRejectionReason.Unavailable)]
    public async Task AdmissionDenialDoesNotDispatchOrRetry(EndpointLeaseRejectionReason reason) {
        var selector = new Selector((_, _, _) => ValueTask.FromResult<EndpointLeaseResult<string>>(
            new EndpointLeaseRejected(reason)));
        var executor = new LoadBalancingExecutor<string>(selector, new ControlledClock());
        var result = await executor.ExecuteOnceAsync<int>(default, Attempt, Deadline,
            static (_, _) => throw new InvalidOperationException("Denied admission must not run work."), Cancellation);
        Assert.Equal(LoadBalancingExecutionStatus.AdmissionDenied, result.Status);
        Assert.Equal(reason, result.AdmissionDenial);
        Assert.Throws<InvalidOperationException>(() => result.Value);
        Assert.Equal(1, selector.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyAdmissionIsASelectorErrorAndNeverDispatches(bool nullCase) {
        EndpointLeaseResult<string> malformed = nullCase
            ? new EndpointLeaseResult<string>((EndpointLeaseGranted<string>)null!)
            : default;
        var selector = new Selector((_, _, _) => ValueTask.FromResult(malformed));
        var executor = new LoadBalancingExecutor<string>(selector, new ControlledClock());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOnceAsync<int>(default, Attempt, Deadline,
                static (_, _) => throw new InvalidOperationException("Empty admission must not dispatch."),
                Cancellation).AsTask());
        Assert.Equal("The selector did not return an admission decision.", error.Message);
        Assert.Equal(1, selector.Calls);
    }

    [Fact]
    public async Task DeadlineWhileNoncooperativeAdmissionIsPendingRejectsAndReleasesItsLateGrant() {
        var clock = new ControlledClock();
        var pending = new TaskCompletionSource<EndpointLeaseResult<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selector = new Selector((_, _, _) => new(pending.Task));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        var lease = new Lease(new());
        int workCalls = 0;
        var waiting = executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) => {
            Interlocked.Increment(ref workCalls);
            return ValueTask.FromResult(new LoadBalancingWorkResult<int>(7));
        }, Cancellation).AsTask();
        Assert.Equal(1, selector.Calls);
        clock.Expire();
        try {
            var stopped = await waiting.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, stopped.Status);
            Assert.False(lease.Released.Task.IsCompleted);
        } finally {
            pending.TrySetResult(new EndpointLeaseGranted<string>(lease));
        }
        await lease.Released.Task.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(0, workCalls);
        Assert.Equal(1, lease.Releases);
        Assert.Equal(1, clock.Created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerStopsWaitingWhileWorkKeepsItsLeaseAndReportsItsActualOutcome(bool callerCanceled) {
        var clock = new ControlledClock();
        ConcurrentQueue<string> events = new();
        var lease = new Lease(events);
        var completion = new TaskCompletionSource<LoadBalancingWorkResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var granted = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(granted, clock);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        CancellationToken operationToken = default;
        var waiting = executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, token) => {
            events.Enqueue("work");
            operationToken = token;
            return new(completion.Task);
        }, caller.Token).AsTask();

        try {
            Assert.Equal(["work"], events.ToArray());
            if(callerCanceled) {
                await caller.CancelAsync();
                var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TestGuard, Cancellation));
                Assert.Equal(caller.Token, error.CancellationToken);
            } else {
                clock.Expire();
                Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, (await waiting.WaitAsync(TestGuard, Cancellation)).Status);
            }
            Assert.True(operationToken.IsCancellationRequested);
            Assert.False(lease.Released.Task.IsCompleted);
            Assert.Equal(["work"], events.ToArray());
        } finally {
            completion.TrySetResult(new LoadBalancingWorkResult<int>(7, EndpointObservation.Responded));
        }

        await lease.Released.Task.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(["work", "Responded", "release"], events.ToArray());
        Assert.Equal(1, lease.Releases);
        Assert.Equal(1, granted.Calls);
        Assert.Equal(1, clock.Created);
    }

    [Fact]
    public async Task ABlockedOperationCancellationCallbackCannotHoldTheDeadlineWaiter() {
        var clock = new ControlledClock();
        var lease = new Lease(new());
        var granted = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(granted, clock);
        using ManualResetEventSlim unblock = new(initialState: false);
        var callbackEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var physicalWork = new TaskCompletionSource<LoadBalancingWorkResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationTokenRegistration registration = default;
        var waiting = executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, token) => {
            registration = token.Register(() => {
                callbackEntered.TrySetResult();
                try {
                    unblock.Wait(Cancellation);
                } finally {
                    callbackFinished.TrySetResult();
                }
            });
            return new(physicalWork.Task);
        }, Cancellation).AsTask();
        clock.Expire();
        try {
            await callbackEntered.Task.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, (await waiting.WaitAsync(TestGuard, Cancellation)).Status);
            Assert.False(callbackFinished.Task.IsCompleted);
            Assert.False(lease.Released.Task.IsCompleted);
        } finally {
            unblock.Set();
            physicalWork.TrySetResult(new LoadBalancingWorkResult<int>(1));
            await registration.DisposeAsync();
        }
        await callbackFinished.Task.WaitAsync(TestGuard, Cancellation);
        await lease.Released.Task.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(1, lease.Releases);
    }

    [Fact]
    public async Task SuccessfulOwnedValueTransfersToCallerWithoutCleanup() {
        var lease = new Lease(new());
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, new ControlledClock());
        object expected = new();
        int cleanups = 0;
        var returned = await executor.ExecuteOwnedOnceAsync(default, Attempt, Deadline,
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<object>(expected)), _ => {
                Interlocked.Increment(ref cleanups);
                return ValueTask.CompletedTask;
            }, Cancellation);

        Assert.Equal(LoadBalancingExecutionStatus.Completed, returned.Status);
        Assert.Same(expected, returned.Value);
        Assert.Equal(1, lease.Releases);
        Assert.Equal(0, cleanups);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StopAbandonsReadyOrLateOwnedValueOnceEvenIfCleanupFaults(bool workIsAlreadyReady) {
        var clock = new ControlledClock();
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var lease = new Lease(new(), beforeRelease: workIsAlreadyReady ? caller.Cancel : null);
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        object expected = new();
        var work = new TaskCompletionSource<LoadBalancingWorkResult<object>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanupEntered = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asyncCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var meter = new MeterListener();
        AsyncLocal<bool> observe = new() { Value = true };
        meter.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == "Wiaoj.LoadBalancing" && instrument.Name == "wiaoj.load_balancing.execution.faults")
                listener.EnableMeasurementEvents(instrument);
        };
        meter.SetMeasurementEventCallback<long>((_, _, tags, _) => {
            if(!observe.Value)
                return;
            foreach(var tag in tags)
                if(tag.Key == "phase" && Equals(tag.Value, "AbandonedResultCleanup"))
                    reported.TrySetResult();
        });
        meter.Start();
        int cleanups = 0;

        var waiting = executor.ExecuteOwnedOnceAsync<object>(default, Attempt, Deadline,
            (_, _) => workIsAlreadyReady ? ValueTask.FromResult(new LoadBalancingWorkResult<object>(expected)) : new(work.Task),
            owned => {
                Interlocked.Increment(ref cleanups);
                cleanupEntered.TrySetResult(owned);
                if(workIsAlreadyReady)
                    throw new InvalidOperationException("Synchronous abandoned cleanup fault.");
                return new ValueTask(asyncCleanup.Task);
            }, caller.Token).AsTask();
        try {
            if(workIsAlreadyReady) {
                var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TestGuard, Cancellation));
                Assert.Equal(caller.Token, failure.CancellationToken);
            } else {
                clock.Expire();
                Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
                    (await waiting.WaitAsync(TestGuard, Cancellation)).Status);
                Assert.False(cleanupEntered.Task.IsCompleted);
                work.TrySetResult(new LoadBalancingWorkResult<object>(expected));
            }
            Assert.Same(expected, await cleanupEntered.Task.WaitAsync(TestGuard, Cancellation));
            if(!workIsAlreadyReady)
                asyncCleanup.TrySetException(new InvalidOperationException("Asynchronous abandoned cleanup fault."));
            await reported.Task.WaitAsync(TestGuard, Cancellation);
        } finally {
            work.TrySetResult(new LoadBalancingWorkResult<object>(expected));
            asyncCleanup.TrySetResult();
        }
        Assert.Equal(1, lease.Releases);
        Assert.Equal(1, cleanups);
    }

    [Fact]
    public async Task LeaseReleaseFailureAbandonsProducedValueWithoutReplacingTheReleaseError() {
        var releaseFailure = new InvalidOperationException("lease release");
        var lease = new Lease(new(), releaseFailure);
        var selector = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(selector, new ControlledClock());
        object expected = new();
        object? abandoned = null;
        int cleanups = 0;
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            executor.ExecuteOwnedOnceAsync(default, Attempt, Deadline,
                (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<object>(expected)), value => {
                    abandoned = value;
                    cleanups++;
                    return ValueTask.FromException(new InvalidOperationException("result cleanup"));
                }, Cancellation).AsTask());

        Assert.Same(releaseFailure, actual);
        Assert.Same(expected, abandoned);
        Assert.Equal(1, cleanups);
        Assert.Equal(1, lease.Releases);
    }

    [Fact]
    public async Task DetachedDisposalFaultIsObservedAndWorkFaultWinsACleanupFault() {
        using var meter = new MeterListener();
        var fault = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AsyncLocal<bool> observe = new() { Value = true };
        meter.InstrumentPublished = (instrument, listener) => {
            if(instrument.Meter.Name == "Wiaoj.LoadBalancing" && instrument.Name == "wiaoj.load_balancing.execution.faults")
                listener.EnableMeasurementEvents(instrument);
        };
        meter.SetMeasurementEventCallback<long>((_, _, tags, _) => {
            if(!observe.Value)
                return;
            foreach(var tag in tags)
                if(tag.Key == "phase" && Equals(tag.Value, "DetachedOwner"))
                    fault.TrySetResult();
        });
        meter.Start();

        var clock = new ControlledClock();
        var releaseError = new InvalidOperationException("release");
        var lease = new Lease(new(), releaseError);
        var granted = new Selector((_, _, _) => Grant(lease));
        var executor = new LoadBalancingExecutor<string>(granted, clock);
        var work = new TaskCompletionSource<LoadBalancingWorkResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) => new(work.Task), Cancellation).AsTask();
        clock.Expire();
        try {
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded, (await waiting.WaitAsync(TestGuard, Cancellation)).Status);
            Assert.False(lease.Released.Task.IsCompleted);
        } finally {
            work.TrySetResult(new LoadBalancingWorkResult<int>(3));
        }
        await fault.Task.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(1, lease.Releases);

        var workError = new InvalidOperationException("work");
        var anotherLease = new Lease(new(), releaseError);
        var another = new LoadBalancingExecutor<string>(
            new Selector((_, _, _) => Grant(anotherLease)),
            new ControlledClock());
        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            another.ExecuteOnceAsync<int>(default, Attempt, Deadline, (_, _) => throw workError, Cancellation).AsTask());
        Assert.Same(workError, actual);
        Assert.Equal(1, anotherLease.Releases);
    }

    [Fact]
    public async Task InvalidDeadlineOnExistingOverloadsReturnsFaultedValueTask() {
        var clock = new ControlledClock();
        var selector = new Selector((_, _, _) => throw new InvalidOperationException("Invalid deadline cannot select."));
        var executor = new LoadBalancingExecutor<string>(selector, clock);

        var plain = executor.ExecuteOnceAsync<int>(default, Attempt, TimeSpan.Zero,
            static (_, _) => throw new InvalidOperationException("Invalid deadline cannot dispatch."), Cancellation);
        var owned = executor.ExecuteOwnedOnceAsync<int>(default, Attempt, TimeSpan.Zero,
            static (_, _) => throw new InvalidOperationException("Invalid deadline cannot dispatch."),
            static _ => ValueTask.CompletedTask, Cancellation);

        Assert.Equal("timeout", (await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => plain.AsTask())).ParamName);
        Assert.Equal("timeout", (await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => owned.AsTask())).ParamName);
        Assert.Equal(0, clock.Created);
        Assert.Equal(0, selector.Calls);
    }

    [Fact]
    public async Task NamedLogicalPolicyChargesOnceAndRefusesBeforeSelection() {
        const string policy = "logical-upload";
        var clock = new ControlledClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseTokenBucket(2, TimeSpan.FromDays(1))));
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var first = new Lease(new());
        var second = new Lease(new());
        var leases = new Queue<Lease>([first, second]);
        var selector = new Selector((_, _, _) => Grant(leases.Dequeue()));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        int workCalls = 0;
        Assert.Equal(1, Assert.IsType<LoadBalancingExecutionResult<int>>((await RunAsync()).Value).Value);
        Assert.Equal(2, Assert.IsType<LoadBalancingExecutionResult<int>>((await RunAsync()).Value).Value);
        var denied = Assert.IsType<LogicalAdmissionRejected<RateLimitRejection>>((await RunAsync()).Value).Reason;
        var direct = await limiter.TryAcquireAsync(policy, "tenant", 1, Cancellation);
        Assert.True(direct.TryGetValue(out RateLimitRejection expected));
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, denied.Reason);
        Assert.Equal(0L, denied.RemainingQuota?.Value);
        Assert.True(denied.RetryAdvice?.Delay > TimeSpan.Zero);
        Assert.Equal(expected, denied);
        Assert.Equal(2, workCalls);
        Assert.Equal(2, selector.Calls);
        Assert.Equal(1, first.Releases);
        Assert.Equal(1, second.Releases);

        ValueTask<LogicalLoadBalancingResult<int, RateLimitRejection>> RunAsync() =>
            executor.ExecuteWithNamedRateLimitAsync(limiter, policy, "tenant", 1, default, Attempt, Deadline,
                (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(++workCalls)), Cancellation);
    }

    [Fact]
    public async Task NamedFailClosedStorePolicyPreservesUnavailableAndNeverSelects() {
        const string policy = "strict";
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p
            .UseAlgorithm(_ => new UnavailableStoreAlgorithm())
            .OnStoreFailure(StoreFailureBehavior.FailClosed, error => error is TimeoutException)));
        await using var provider = services.BuildServiceProvider();
        var selector = new Selector((_, _, _) => throw new InvalidOperationException("Quota refused before selection."));
        var executor = new LoadBalancingExecutor<string>(selector, new ControlledClock());
        var result = await executor.ExecuteWithNamedRateLimitAsync<string, int>(provider.GetRequiredService<IRateLimiter>(),
            policy, "tenant", 1, default, Attempt, Deadline,
            static (_, _) => throw new InvalidOperationException("Quota refused before dispatch."), Cancellation);
        var denial = Assert.IsType<LogicalAdmissionRejected<RateLimitRejection>>(result.Value).Reason;
        Assert.Equal(RateLimitRejectionReason.StoreUnavailable, denial.Reason);
        Assert.Null(denial.RetryAdvice?.Delay);
        Assert.Equal(0, selector.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateLogicalGrantCannotStartSelectionAfterCallerStops(bool callerCancels) {
        var clock = new ControlledClock();
        var pending = new TaskCompletionSource<LogicalAdmissionDecision<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var selector = new Selector((_, _, _) => throw new InvalidOperationException("Late grant cannot select."));
        var executor = new LoadBalancingExecutor<string>(selector, clock);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var waiting = executor.ExecuteOnceWithLogicalAdmissionAsync<int, int>(default, Attempt, Deadline,
            _ => new(pending.Task), static (_, _) => throw new InvalidOperationException("Late grant cannot dispatch."),
            caller.Token).AsTask();
        Assert.Equal(1, clock.Created);
        if(callerCancels) {
            await caller.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TestGuard, Cancellation));
        } else {
            clock.Expire();
            var result = await waiting.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
                Assert.IsType<LoadBalancingExecutionResult<int>>(result.Value).Status);
        }

        pending.SetResult(new LogicalAdmissionAllowed());
        await clock.Disposed.Task.WaitAsync(TestGuard, Cancellation);
        Assert.Equal(0, selector.Calls);
    }

    [Fact]
    public async Task EndpointNamedQuotaUsesAuthoritativePoolAndLeaseIdentityAcrossKeyedPools() {
        const string policy = "endpoint-quota";
        var clock = new ControlledClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseTokenBucket(1, TimeSpan.FromDays(1))));
        var endpoint = EndpointId.From("same:backend");
        services.AddLoadBalancing(root => {
            root.AddKeyedPool<string>("first", pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(endpoint, "worker-one");
            });
            root.AddKeyedPool<string>("second", pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(endpoint, "worker-two");
            });
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var firstPool = provider.GetRequiredKeyedService<EndpointPool<string>>("first");
        var secondPool = provider.GetRequiredKeyedService<EndpointPool<string>>("second");
        var authority = new EndpointPermitProvider();
        var first = new NamedEndpointRateLimitedExecutor<string>(
            new(firstPool, new RoundRobinPolicy<string>(), new("coord:a"), authority), limiter, policy, clock);
        var second = new NamedEndpointRateLimitedExecutor<string>(
            new(secondPool, new RoundRobinPolicy<string>(), new("coord:b"), authority), limiter, policy, clock);
        int dispatched = 0;
        var firstResult = await first.ExecuteOnceAsync(default, new("first-success"), Deadline, Run, Cancellation);
        var denied = await first.ExecuteOnceAsync(default, new("first-denied"), Deadline, Run, Cancellation);
        var secondResult = await second.ExecuteOnceAsync(default, new("second-success"), Deadline, Run, Cancellation);

        Assert.Equal("worker-one", Assert.IsType<LoadBalancingExecutionResult<string>>(firstResult.Value).Value);
        Assert.Equal("worker-two", Assert.IsType<LoadBalancingExecutionResult<string>>(secondResult.Value).Value);
        var refusal = Assert.IsType<EndpointRateLimitRejected>(denied.Value);
        Assert.Equal(endpoint, refusal.EndpointId);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, refusal.Rejection.Reason);
        Assert.Equal(0L, refusal.Rejection.RemainingQuota?.Value);
        Assert.True(refusal.Rejection.RetryAdvice?.Delay > TimeSpan.Zero);
        Assert.Equal(2, dispatched);
        Assert.Equal(["coord:a", "coord:a", "coord:b"], authority.Requests.Select(request => request.PoolId.Value).ToArray());
        Assert.All(authority.Requests, request => Assert.Equal(endpoint, request.EndpointId));
        Assert.All(authority.Permits, permit => Assert.Equal(1, permit.Releases));
        Assert.Equal(0, Assert.Single(firstPool.Endpoints).InFlight);
        Assert.Equal(0, Assert.Single(secondPool.Endpoints).InFlight);

        ValueTask<LoadBalancingWorkResult<string>> Run(string worker, CancellationToken _) {
            dispatched++;
            return ValueTask.FromResult(new LoadBalancingWorkResult<string>(worker));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateEndpointQuotaDoesNotDispatchAndReleasesTheAuthoritativeLeaseOnce(bool callerCancels) {
        const string policy = "pending-endpoint-quota";
        var clock = new ControlledClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var decision = new TaskCompletionSource<RateLimitDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseAlgorithm(_ =>
            new FixtureEndpointAlgorithm(() => {
                entered.TrySetResult();
                return new(decision.Task);
            }))));
        await using var provider = services.BuildServiceProvider();
        var pool = CreateEndpointQuotaPool();
        var authority = new EndpointPermitProvider();
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new RoundRobinPolicy<string>(), new("coord"), authority), provider.GetRequiredService<IRateLimiter>(), policy, clock);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        int dispatched = 0;
        var waiting = executor.ExecuteOnceAsync(default, Attempt, Deadline, (_, _) =>
            ValueTask.FromResult(new LoadBalancingWorkResult<int>(Interlocked.Increment(ref dispatched))), caller.Token).AsTask();
        bool failed = false;
        try {
            await entered.Task.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(1, clock.Created);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            if(callerCancels) {
                await caller.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TestGuard, Cancellation));
            } else {
                clock.Expire();
                var expired = await waiting.WaitAsync(TestGuard, Cancellation);
                Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
                    Assert.IsType<LoadBalancingExecutionResult<int>>(expired.Value).Status);
            }

            Assert.Equal(0, Assert.Single(authority.Permits).Releases);
        } catch {
            failed = true;
            throw;
        } finally {
            decision.TrySetResult(RateLimitDecision.Allowed());
            await DrainEndpointLeaseAsync(pool, failed);
        }
        Assert.Equal(0, dispatched);
        Assert.Equal(1, Assert.Single(authority.Permits).Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public async Task EndpointQuotaGrantKeepsCapacityForAlreadyDispatchedWorkAfterDeadline() {
        const string policy = "dispatched-endpoint-quota";
        var clock = new ControlledClock();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseTokenBucket(1, TimeSpan.FromDays(1))));
        await using var provider = serviceCollection.BuildServiceProvider();
        var pool = CreateEndpointQuotaPool();
        var authority = new EndpointPermitProvider();
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new RoundRobinPolicy<string>(), new("coord"), authority), provider.GetRequiredService<IRateLimiter>(), policy, clock);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var physicalWork = new TaskCompletionSource<LoadBalancingWorkResult<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = executor.ExecuteOnceAsync(default, Attempt, Deadline, (_, _) => {
            entered.TrySetResult();
            return new ValueTask<LoadBalancingWorkResult<int>>(physicalWork.Task);
        }, Cancellation).AsTask();
        bool failed = false;
        try {
            await entered.Task.WaitAsync(TestGuard, Cancellation);
            clock.Expire();
            var result = await waiting.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
                Assert.IsType<LoadBalancingExecutionResult<int>>(result.Value).Status);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            Assert.Equal(0, Assert.Single(authority.Permits).Releases);
        } catch {
            failed = true;
            throw;
        } finally {
            physicalWork.TrySetResult(new(1));
            await DrainEndpointLeaseAsync(pool, failed);
        }
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
        Assert.Equal(1, Assert.Single(authority.Permits).Releases);
    }

    [Fact]
    public async Task EndpointQuotaExceptionIsPreservedAndAuthorityRefusalNeverDebits() {
        const string policy = "faulting-endpoint-quota";
        var error = new TimeoutException("store operation failed");
        int checks = 0;
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseAlgorithm(_ =>
            new FixtureEndpointAlgorithm(() => {
                checks++;
                return ValueTask.FromException<RateLimitDecision>(error);
            }))));
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var pool = CreateEndpointQuotaPool();
        var authority = new EndpointPermitProvider();
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new RoundRobinPolicy<string>(), new("coord"), authority), limiter, policy);
        var actual = await Assert.ThrowsAsync<TimeoutException>(() =>
            executor.ExecuteOnceAsync<int>(default, Attempt, Deadline, NeverDispatch, Cancellation).AsTask());
        Assert.Same(error, actual);
        Assert.Equal(1, checks);
        Assert.Equal(1, Assert.Single(authority.Permits).Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);

        var denied = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new RoundRobinPolicy<string>(), new("coord"), new EndpointPermitProvider(refuse: true)), limiter, policy);
        var unavailable = await denied.ExecuteOnceAsync<int>(default, new("no-authority"), Deadline, NeverDispatch, Cancellation);
        Assert.Equal(EndpointLeaseRejectionReason.Unavailable,
            Assert.IsType<LoadBalancingExecutionResult<int>>(unavailable.Value).AdmissionDenial);
        Assert.Equal(1, checks);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);

        static ValueTask<LoadBalancingWorkResult<int>> NeverDispatch(string _, CancellationToken __) =>
            throw new InvalidOperationException("Admission or quota did not grant.");
    }

    [Fact]
    public async Task ComposedNamedQuotaChargesLogicalOnceAndKeepsKeyedEndpointLeasesIndependent() {
        const string logicalPolicy = "composed-logical";
        const string endpointPolicy = "composed-endpoint";
        const string logicalKey = "tenant";
        var clock = new ControlledClock();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy(logicalPolicy, p => p.UseTokenBucket(6, TimeSpan.FromDays(1)));
            rate.AddPolicy(endpointPolicy, p => p.UseTokenBucket(1, TimeSpan.FromSeconds(64)));
        });
        var endpoint = EndpointId.From("shared:name");
        services.AddLoadBalancing(root => {
            root.AddKeyedPool<string>("pool-one", pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(endpoint, "first");
            });
            root.AddKeyedPool<string>("pool-two", pool => {
                pool.ConfigurePool(new EndpointPoolOptions { RequireExternalCapacity = true });
                pool.AddEndpoint(endpoint, "second");
            });
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var authority = new EndpointPermitProvider();
        var firstPool = provider.GetRequiredKeyedService<EndpointPool<string>>("pool-one");
        var secondPool = provider.GetRequiredKeyedService<EndpointPool<string>>("pool-two");
        var first = new NamedEndpointRateLimitedExecutor<string>(
            new(firstPool, new RoundRobinPolicy<string>(), new("coord-one"), authority), limiter, endpointPolicy, clock);
        var second = new NamedEndpointRateLimitedExecutor<string>(
            new(secondPool, new RoundRobinPolicy<string>(), new("coord-two"), authority), limiter, endpointPolicy, clock);
        var dispatched = new List<string>();
        Assert.Throws<ArgumentException>(() => first.ExecuteWithLogicalQuotaAsync(
            endpointPolicy, logicalKey, 2, default, new("invalid-same-policy"), Deadline, Run, Cancellation));
        Assert.Equal(0, clock.Created);

        var firstResult = await Execute(first, "first-success");
        var endpointDenied = await Execute(first, "first-endpoint-denied");
        var secondResult = await Execute(second, "second-success");
        var logicalDenied = await Execute(second, "second-logical-denied");

        Assert.Equal("first", Assert.IsType<LoadBalancingExecutionResult<string>>(firstResult.Value).Value);
        Assert.Equal("second", Assert.IsType<LoadBalancingExecutionResult<string>>(secondResult.Value).Value);
        var refusedEndpoint = Assert.IsType<EndpointRateLimitRejected>(endpointDenied.Value);
        Assert.Equal(endpoint, refusedEndpoint.EndpointId);
        Assert.Equal(new RateLimitRejection(RateLimitRejectionReason.QuotaExceeded, TimeSpan.FromSeconds(64), 0),
            refusedEndpoint.Rejection);
        var refusedLogical = Assert.IsType<LogicalAdmissionRejected<RateLimitRejection>>(logicalDenied.Value);
        var direct = await limiter.TryAcquireAsync(logicalPolicy, logicalKey, 2, Cancellation);
        Assert.True(direct.TryGetValue(out RateLimitRejection actual));
        Assert.Equal(actual, refusedLogical.Reason);
        Assert.Equal(RateLimitRejectionReason.QuotaExceeded, refusedLogical.Reason.Reason);
        Assert.Equal(["first", "second"], dispatched);
        Assert.Equal(["first-success", "first-endpoint-denied", "second-success"],
            authority.Requests.Select(request => request.AttemptId.Value).ToArray());
        Assert.Equal(3, authority.Permits.Count);
        Assert.All(authority.Permits, permit => Assert.Equal(1, permit.Releases));
        Assert.Equal(4, clock.Created);
        Assert.Equal(0, Assert.Single(firstPool.Endpoints).InFlight);
        Assert.Equal(0, Assert.Single(secondPool.Endpoints).InFlight);

        ValueTask<NamedQuotaExecutionResult<string>> Execute(NamedEndpointRateLimitedExecutor<string> executor, string attempt) =>
            executor.ExecuteWithLogicalQuotaAsync(logicalPolicy, logicalKey, 2, default, new(attempt), Deadline, Run, Cancellation);

        ValueTask<LoadBalancingWorkResult<string>> Run(string worker, CancellationToken _) {
            dispatched.Add(worker);
            return ValueTask.FromResult(new LoadBalancingWorkResult<string>(worker));
        }
    }

    [Fact]
    public async Task ComposedDeadlineDuringEndpointQuotaKeepsLogicalDebitAndDrainsLateGrant() {
        const string logicalPolicy = "deadline-logical";
        const string endpointPolicy = "deadline-endpoint";
        const string logicalKey = "tenant";
        var clock = new ControlledClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var endpointDecision = new TaskCompletionSource<RateLimitDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        services.AddWiaojRateLimiting(rate => {
            rate.AddPolicy(logicalPolicy, p => p.UseTokenBucket(1, TimeSpan.FromSeconds(64)));
            rate.AddPolicy(endpointPolicy, p => p.UseAlgorithm(_ => new FixtureEndpointAlgorithm(() => {
                entered.TrySetResult();
                return new(endpointDecision.Task);
            })));
        });
        await using var provider = services.BuildServiceProvider();
        var limiter = provider.GetRequiredService<IRateLimiter>();
        var authority = new EndpointPermitProvider();
        var pool = CreateEndpointQuotaPool();
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new RoundRobinPolicy<string>(), new("coord"), authority), limiter, endpointPolicy, clock);
        int dispatched = 0;
        var waiting = executor.ExecuteWithLogicalQuotaAsync(logicalPolicy, logicalKey, 1, default, Attempt, Deadline,
            (_, _) => ValueTask.FromResult(new LoadBalancingWorkResult<int>(Interlocked.Increment(ref dispatched))),
            Cancellation).AsTask();
        bool failed = false;
        try {
            await entered.Task.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(1, clock.Created);
            Assert.Equal(1, Assert.Single(pool.Endpoints).InFlight);
            clock.Expire();
            var expired = await waiting.WaitAsync(TestGuard, Cancellation);
            Assert.Equal(LoadBalancingExecutionStatus.DeadlineExceeded,
                Assert.IsType<LoadBalancingExecutionResult<int>>(expired.Value).Status);
            Assert.Equal(0, Assert.Single(authority.Permits).Releases);
            var wouldRetry = await limiter.TryAcquireAsync(logicalPolicy, logicalKey, 1, Cancellation);
            Assert.Equal(RateLimitRejectionReason.QuotaExceeded, wouldRetry.RejectionReason);
        } catch {
            failed = true;
            throw;
        } finally {
            endpointDecision.TrySetResult(RateLimitDecision.Allowed());
            await DrainEndpointLeaseAsync(pool, failed);
        }

        Assert.Equal(0, dispatched);
        Assert.Equal(1, Assert.Single(authority.Permits).Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    [Fact]
    public async Task OriginalTypedEndpointQuotaRefusalSurvivesThrowingExternalRelease() {
        const string policy = "endpoint-refused";
        var refusal = RateLimitDecision.Denied(RateLimitRejectionReason.StoreUnavailable, remaining: 3);
        var services = new ServiceCollection();
        services.AddWiaojRateLimiting(rate => rate.AddPolicy(policy, p => p.UseAlgorithm(_ =>
            new FixtureEndpointAlgorithm(() => ValueTask.FromResult(refusal)))));
        await using var provider = services.BuildServiceProvider();
        var pool = CreateEndpointQuotaPool();
        var authority = new EndpointPermitProvider(throwOnRelease: true);
        var executor = new NamedEndpointRateLimitedExecutor<string>(
            new(pool, new RoundRobinPolicy<string>(), new("coord"), authority), provider.GetRequiredService<IRateLimiter>(), policy);
        var result = await executor.ExecuteOnceAsync<int>(default, Attempt, Deadline,
            static (_, _) => throw new InvalidOperationException("A denied endpoint must not dispatch."), Cancellation);

        Assert.True(refusal.TryGetValue(out RateLimitRejection expected));
        Assert.Equal(expected, Assert.IsType<EndpointRateLimitRejected>(result.Value).Rejection);
        Assert.Equal(1, Assert.Single(authority.Permits).Releases);
        Assert.Equal(0, Assert.Single(pool.Endpoints).InFlight);
    }

    private static async Task DrainEndpointLeaseAsync(EndpointPool<string> pool, bool preservePrimaryFailure) {
        // CTS may dispose its scheduled timer while firing, before the detached owner releases anything.
        // The pool drain completes only after the joint lease attempts external release and returns local capacity.
        using var timeout = new CancellationTokenSource(TestGuard);
        try {
            Assert.True(await pool.DrainAsync(Assert.Single(pool.Endpoints).Id, timeout.Token));
        } catch(OperationCanceledException) when(preservePrimaryFailure && timeout.IsCancellationRequested) {
            // The gate was opened; drain timeout must not replace the original test failure.
        }
    }

    private static EndpointPool<string> CreateEndpointQuotaPool() =>
        new([new(EndpointId.From("backend"), "worker")], new EndpointPoolOptions { RequireExternalCapacity = true });

    private sealed class FixtureEndpointAlgorithm(Func<ValueTask<RateLimitDecision>> decide) : IRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            decide();
    }

    private sealed class EndpointPermitProvider(bool refuse = false, bool throwOnRelease = false) : ILoadBalancingCapacityProvider {
        public List<EndpointPermit> Permits { get; } = [];
        public List<LoadBalancingCapacityRequest> Requests { get; } = [];
        public ValueTask<LoadBalancingCapacityResult> ReserveAsync(LoadBalancingCapacityRequest request,
            CancellationToken cancellationToken = default) {
            Requests.Add(request);
            if(refuse)
                return ValueTask.FromResult(LoadBalancingCapacityResult.Unavailable);
            var permit = new EndpointPermit(throwOnRelease);
            Permits.Add(permit);
            return ValueTask.FromResult(LoadBalancingCapacityResult.Granted(permit));
        }
    }

    private sealed class EndpointPermit(bool throwOnRelease) : IAsyncDisposable {
        private int _releases;
        public int Releases => Volatile.Read(ref _releases);
        public ValueTask DisposeAsync() {
            Interlocked.Increment(ref _releases);
            return throwOnRelease ? ValueTask.FromException(new InvalidOperationException("Fixture external release failed."))
                : ValueTask.CompletedTask;
        }
    }

    private sealed class UnavailableStoreAlgorithm : IStoreBackedRateLimitAlgorithm {
        public ValueTask<RateLimitDecision> TryAcquireAsync(string key, int cost, CancellationToken cancellationToken = default) =>
            ValueTask.FromException<RateLimitDecision>(new TimeoutException("Fixture store unavailable."));

        public ValueTask<RateLimitDecision> TryAcquireWithStoreFallbackAsync(string key, int cost,
            Func<Exception, RateLimitDecision?>? onStoreFailure, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            var error = new TimeoutException("Fixture store unavailable.");
            return onStoreFailure?.Invoke(error) is { } decision
                ? ValueTask.FromResult(decision) : ValueTask.FromException<RateLimitDecision>(error);
        }
    }

    private static ValueTask<EndpointLeaseResult<string>> Grant(IAsyncLoadBalancerLease<string> lease) =>
        ValueTask.FromResult<EndpointLeaseResult<string>>(new EndpointLeaseGranted<string>(lease));

    private sealed class Selector(Func<LoadBalancingContext, LoadBalancingAttemptId, CancellationToken,
        ValueTask<EndpointLeaseResult<string>>> acquire) : IAsyncLoadBalancer<string> {
        public int Calls { get; private set; }
        public ValueTask<EndpointLeaseResult<string>> AcquireAsync(
            LoadBalancingContext context, LoadBalancingAttemptId attemptId, CancellationToken cancellationToken = default) {
            Calls++;
            return acquire(context, attemptId, cancellationToken);
        }
    }

    private sealed class Lease(ConcurrentQueue<string> events, Exception? releaseError = null, Action? beforeRelease = null)
        : IAsyncLoadBalancerLease<string>, IEndpointObservation {
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Releases { get; private set; }
        public EndpointId EndpointId { get; } = EndpointId.From("selected");
        public string Endpoint => "worker";
        public bool TryRecord(EndpointObservation outcome) {
            events.Enqueue(outcome.ToString());
            return true;
        }
        public ValueTask DisposeAsync() {
            Releases++;
            events.Enqueue("release");
            beforeRelease?.Invoke();
            Released.TrySetResult();
            return releaseError is null ? ValueTask.CompletedTask : ValueTask.FromException(releaseError);
        }
    }

    private sealed class ControlledClock : TimeProvider {
        private ControlledTimer? _timer;
        public override long GetTimestamp() => 0;
        public TimeSpan Due { get; private set; }
        public int Created { get; private set; }
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            Due = dueTime;
            Created++;
            return _timer = new ControlledTimer(callback, state, Disposed);
        }
        public void Expire() => (_timer ?? throw new InvalidOperationException("No deadline scheduled.")).Expire();

        private sealed class ControlledTimer(TimerCallback callback, object? state, TaskCompletionSource disposed) : ITimer {
            private int _invoked;
            public void Expire() {
                if(Interlocked.Exchange(ref _invoked, 1) == 0)
                    callback(state);
            }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException("One fixed deadline.");
            public void Dispose() {
                Interlocked.Exchange(ref _invoked, 1);
                disposed.TrySetResult();
            }
            public ValueTask DisposeAsync() {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
