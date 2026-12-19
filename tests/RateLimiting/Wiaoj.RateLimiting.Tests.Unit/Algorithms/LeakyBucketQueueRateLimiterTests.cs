using Microsoft.Extensions.Time.Testing;
using Wiaoj.RateLimiting.Tests.Unit.Fakes;
using Xunit;

namespace Wiaoj.RateLimiting.Tests.Unit.Algorithms;

[Trait("Category", "Unit")]
[Trait("Component", "RateLimiting")]
[Trait("Feature", "LeakyBucketQueue")]
public sealed class LeakyBucketQueueRateLimiterTests {

    public sealed class TheConstructorValidation {

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void GivenZeroOrNegativeCapacity_ThrowsArgumentOutOfRangeException(int invalidCapacity) {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new LeakyBucketQueueRateLimiter(invalidCapacity, TimeSpan.FromSeconds(1)));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void GivenZeroOrNegativePeriod_ThrowsArgumentOutOfRangeException(long invalidTicks) {
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new LeakyBucketQueueRateLimiter(10, TimeSpan.FromTicks(invalidTicks)));
        }
    }

    public sealed class TheTryAcquireArgumentValidation {

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public async Task GivenNullOrEmptyKey_ThrowsArgumentException(string? invalidKey) {
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5));

            await Assert.ThrowsAnyAsync<ArgumentException>(
                () => limiter.TryAcquireAsync(invalidKey!, cost: 1, TestContext.Current.CancellationToken).AsTask());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public async Task GivenZeroOrNegativeCost_ThrowsArgumentOutOfRangeException(int invalidCost) {
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5));

            await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(
                () => limiter.TryAcquireAsync("client_1", invalidCost, TestContext.Current.CancellationToken).AsTask());
        }
    }

    public sealed class TheQueueSchedulingAndTrafficShaping {

        [Fact]
        public async Task FirstRequestOnIdleQueue_ExecutesImmediatelyWithoutDelay() {
            // Arrange: 5 capacity per 5 seconds (1 unit per second)
            FakeTimeProvider timeProvider = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5), timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_queue_1";

            // Act: First request
            ValueTask<RateLimitDecision> task = limiter.TryAcquireAsync(key, cost: 1, ct);

            // Assert: Completed synchronously without delay
            Assert.True(task.IsCompletedSuccessfully);
            RateLimitDecision decision = await task;
            Assert.True(decision.IsAllowed);
            Assert.Equal(4, decision.Remaining);
        }

        [Fact]
        public async Task EnqueuedRequest_AwaitsUntilItsScheduledSlotArrives() {
            // Arrange: 5 capacity per 5 seconds (1 unit per second)
            FakeTimeProvider timeProvider = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5), timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_queue_2";

            // Request 1 takes slot at t=0s
            await limiter.TryAcquireAsync(key, cost: 1, ct);

            // Act 1: Request 2 scheduled at t=1s (must wait 1 second)
            ValueTask<RateLimitDecision> queuedTask = limiter.TryAcquireAsync(key, cost: 1, ct);

            // Assert 1: Suspended/Waiting
            Assert.False(queuedTask.IsCompleted);

            // Act 2: Advance time by 1 second to release the queued turn
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            RateLimitDecision decision = await queuedTask;

            // Assert 2: Completed and allowed
            Assert.True(decision.IsAllowed);
        }

        [Fact]
        public async Task BacklogExceedingCapacity_IsRejectedImmediatelyWithoutWaiting() {
            // Arrange: Max queue capacity is 2
            FakeTimeProvider timeProvider = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 2, period: TimeSpan.FromSeconds(2), timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "client_queue_full";

            // Fill backlog (Slot 1 at t=0s, Slot 2 at t=1s)
            await limiter.TryAcquireAsync(key, cost: 1, ct);
            ValueTask<RateLimitDecision> slot2 = limiter.TryAcquireAsync(key, cost: 1, ct);

            // Act: Request 3 arrives when backlog is completely full (2/2)
            ValueTask<RateLimitDecision> overflowTask = limiter.TryAcquireAsync(key, cost: 1, ct);

            // Assert: Denied immediately (synchronous rejection without waiting!)
            Assert.True(overflowTask.IsCompletedSuccessfully);
            RateLimitDecision overflowDecision = await overflowTask;
            Assert.False(overflowDecision.IsAllowed);
            Assert.NotNull(overflowDecision.RetryAfter);

            // Clean up suspended task
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await slot2;
        }

        [Fact]
        public async Task RequestWithCostGreaterThanCapacity_IsRejectedImmediately() {
            LeakyBucketQueueRateLimiter limiter = new(capacity: 3, period: TimeSpan.FromSeconds(3));
            CancellationToken ct = TestContext.Current.CancellationToken;

            RateLimitDecision decision = await limiter.TryAcquireAsync("client_over", cost: 5, ct);

            Assert.Null(decision.RetryAfter);
            Assert.False(decision.IsAllowed);
            Assert.Equal(RateLimitRejectionReason.CostExceedsCapacity, decision.RejectionReason);
            Assert.Equal(3, decision.Remaining);
        }
    }

    public sealed class TheCancellationAndRollback {

        [Fact]
        public async Task GivenAlreadyCancelledToken_ThrowsOperationCanceledExceptionImmediately() {
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5));
            using CancellationTokenSource cts = new();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => limiter.TryAcquireAsync("client_precancelled", cost: 1, cts.Token).AsTask());
        }

        [Fact]
        public async Task WhenQueuedRequestIsCancelled_RollsBackReservationInBacklog() {
            // Arrange: 5 capacity per 5 seconds
            FakeTimeProvider timeProvider = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5), timeProvider: timeProvider);
            string key = "client_cancel";

            // Request 1 at t=0s
            RateLimitDecision r1 = await limiter.TryAcquireAsync(key, cost: 1, TestContext.Current.CancellationToken);
            Assert.True(r1.IsAllowed);

            using CancellationTokenSource cts = new();

            // Request 2 queues for slot at t=1s
            ValueTask<RateLimitDecision> queuedTask = limiter.TryAcquireAsync(key, cost: 1, cts.Token);
            Assert.False(queuedTask.IsCompleted);

            // Act: Cancel Request 2 while it's still waiting
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queuedTask.AsTask());

            // Assert: Reservation rolled back! A new request at t=0s takes the freed slot immediately
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            ValueTask<RateLimitDecision> nextTask = limiter.TryAcquireAsync(key, cost: 1, CancellationToken.None);
            Assert.True(nextTask.IsCompletedSuccessfully);
            Assert.True((await nextTask).IsAllowed);
        }

        [Fact]
        public async Task WhenQueuedRequestIsCancelled_NextRequestReclaimsFreedSlot_WithoutExtraWait() {
            // Arrange: 5 capacity per 5 seconds -> 1 slot/sec
            FakeTimeProvider timeProvider = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5), timeProvider: timeProvider);
            string key = "client_cancel_rollback";

            // Request 1 at t=0s: admitted immediately, occupies the [0s, 1s) slot
            RateLimitDecision r1 = await limiter.TryAcquireAsync(key, cost: 1, CancellationToken.None);
            Assert.True(r1.IsAllowed);

            using CancellationTokenSource cts = new();

            // Request 2 at t=0s: queues for the [1s, 2s) slot
            ValueTask<RateLimitDecision> request2Task = limiter.TryAcquireAsync(key, cost: 1, cts.Token);
            Assert.False(request2Task.IsCompleted);

            // Act: cancel Request 2 while it still occupies the [1s, 2s) slot
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request2Task.AsTask());

            // Request 3 at t=0s, right after the cancellation.
            ValueTask<RateLimitDecision> request3Task = limiter.TryAcquireAsync(key, cost: 1, CancellationToken.None);
            Assert.False(request3Task.IsCompleted);

            // Advance just short of 1s: Request 3 must still be waiting.
            timeProvider.Advance(TimeSpan.FromMilliseconds(900));
            Assert.False(request3Task.IsCompleted);

            // Advance past the 1s mark: Request 3 must now complete.
            timeProvider.Advance(TimeSpan.FromMilliseconds(200));
            RateLimitDecision result3 = await request3Task;
            Assert.True(result3.IsAllowed);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task CancellationWhileSamplingTheClock_LeavesColdAndExistingQueuesUntouched(bool existing) {
            QueueClock clock = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 3, period: TimeSpan.FromSeconds(3), timeProvider: clock);
            CancellationToken ct = TestContext.Current.CancellationToken;
            using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            const string key = "same-key";

            if(existing) {
                Assert.True((await limiter.TryAcquireAsync(key, cost: 1, ct)).IsAllowed);
            }

            clock.CancelOnNextSample(canceled);
            var rejected = await limiter.TryAcquireAsync(key, cost: 1, canceled.Token);
            Assert.True(canceled.IsCancellationRequested);
            Assert.False(rejected.IsAllowed);
            Assert.Equal(RateLimitRejectionReason.AcquisitionCanceled, rejected.RejectionReason);
            Assert.Null(rejected.Remaining);
            Assert.Null(rejected.RetryAfter);
            Assert.Empty(clock.ScheduledDelays);

            ValueTask<RateLimitDecision> next = limiter.TryAcquireAsync(key, cost: 1, ct);
            if(existing) {
                Assert.Equal(TimeSpan.FromSeconds(1), Assert.Single(clock.ScheduledDelays));
                clock.Advance(TimeSpan.FromSeconds(1));
            }
            else {
                Assert.True(next.IsCompletedSuccessfully);
                Assert.Empty(clock.ScheduledDelays);
            }
            Assert.True((await next.AsTask().WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public async Task CancelingNonTailReservation_DoesNotDoubleBookSuccessors(int canceledCost) {
            QueueClock clock = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 6, period: TimeSpan.FromSeconds(6), timeProvider: clock);
            CancellationToken ct = TestContext.Current.CancellationToken;
            using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            const string key = "same-key";

            Assert.True((await limiter.TryAcquireAsync(key, cost: 1, ct)).IsAllowed);
            Task<RateLimitDecision> middle = limiter.TryAcquireAsync(key, canceledCost, canceled.Token).AsTask();
            Task<RateLimitDecision> survivor = limiter.TryAcquireAsync(key, cost: 1, ct).AsTask();
            TimeSpan survivorStart = TimeSpan.FromSeconds(1 + canceledCost);
            Assert.Equal(TimeSpan.FromSeconds(1), clock.ScheduledDelays[0]);
            Assert.Equal(survivorStart, clock.ScheduledDelays[1]);

            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => middle);
            Task<RateLimitDecision> next = limiter.TryAcquireAsync(key, cost: 1, ct).AsTask();
            Assert.Equal(survivorStart + TimeSpan.FromSeconds(1), clock.ScheduledDelays[2]);

            clock.Advance(survivorStart);
            Assert.True((await survivor.WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
            Assert.False(next.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True((await next.WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
        }

        [Fact]
        public async Task OldCancellationAfterReset_CannotRefundNewQueue() {
            QueueClock clock = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5), timeProvider: clock);
            CancellationToken ct = TestContext.Current.CancellationToken;
            using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            const string key = "same-key";

            Assert.True((await limiter.TryAcquireAsync(key, cost: 1, ct)).IsAllowed);
            Task<RateLimitDecision> old = limiter.TryAcquireAsync(key, cost: 1, canceled.Token).AsTask();
            limiter.Reset();

            Assert.True((await limiter.TryAcquireAsync(key, cost: 1, ct)).IsAllowed);
            Task<RateLimitDecision> newTail = limiter.TryAcquireAsync(key, cost: 1, ct).AsTask();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => old);
            Task<RateLimitDecision> next = limiter.TryAcquireAsync(key, cost: 1, ct).AsTask();
            Assert.Equal(TimeSpan.FromSeconds(1), clock.ScheduledDelays[1]);
            Assert.Equal(TimeSpan.FromSeconds(2), clock.ScheduledDelays[2]);

            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True((await newTail.WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
            Assert.False(next.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True((await next.WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
        }

        [Fact]
        public async Task CancellationAfterRelease_DoesNotRefundAConsumedSlot() {
            QueueClock clock = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 5, period: TimeSpan.FromSeconds(5), timeProvider: clock);
            CancellationToken ct = TestContext.Current.CancellationToken;
            using CancellationTokenSource canceled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            const string key = "same-key";

            Assert.True((await limiter.TryAcquireAsync(key, cost: 1, ct)).IsAllowed);
            Task<RateLimitDecision> tail = limiter.TryAcquireAsync(key, cost: 1, canceled.Token).AsTask();
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True((await tail.WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
            canceled.Cancel();

            Task<RateLimitDecision> next = limiter.TryAcquireAsync(key, cost: 1, ct).AsTask();
            Assert.Equal(TimeSpan.FromSeconds(1), clock.ScheduledDelays[1]);
            Assert.False(next.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.True((await next.WaitAsync(TimeSpan.FromSeconds(5), ct)).IsAllowed);
        }

    }

    public sealed class TheKeyIsolation {

        [Fact]
        public async Task DifferentKeys_MaintainIndependentQueuesAndSchedules() {
            FakeTimeProvider timeProvider = new();
            LeakyBucketQueueRateLimiter limiter = new(capacity: 2, period: TimeSpan.FromSeconds(2), timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Fill queue for Key A
            await limiter.TryAcquireAsync("client_a", cost: 1, ct);
            ValueTask<RateLimitDecision> aQueued = limiter.TryAcquireAsync("client_a", cost: 1, ct);

            // Key B executes immediately on its own idle queue
            ValueTask<RateLimitDecision> bTask = limiter.TryAcquireAsync("client_b", cost: 1, ct);

            Assert.False(aQueued.IsCompleted);
            Assert.True(bTask.IsCompletedSuccessfully);
            Assert.True((await bTask).IsAllowed);

            timeProvider.Advance(TimeSpan.FromSeconds(1));
            await aQueued;
        }
    }

    public sealed class TheClockSkewAndNtpImmunity {

        [Fact]
        public async Task WhenSystemClockJumpsBackward_NewRequestsAreNotBlockedByDrift() {
            // Arrange
            FakeTimeProvider fakeTime = new();
            ClockSkewTimeProvider timeProvider = new(fakeTime);
            LeakyBucketQueueRateLimiter limiter = new(capacity: 2, period: TimeSpan.FromSeconds(2), timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "leaky_ntp_subsequent";

            // First request consumes initial slot at T0
            RateLimitDecision first = await limiter.TryAcquireAsync(key, cost: 1, ct);
            Assert.True(first.IsAllowed);

            // Act
            // System wall-clock jumps backward by 1 hour
            timeProvider.WallClockOffset = TimeSpan.FromHours(-1);

            // 2 seconds elapse in physical monotonic time (draining the backlog)
            fakeTime.Advance(TimeSpan.FromSeconds(2));

            // Subsequent request arrives after clock skew
            RateLimitDecision second = await limiter.TryAcquireAsync(key, cost: 1, ct);

            // Assert
            Assert.True(second.IsAllowed);
        }

        [Fact]
        public async Task WhenSystemClockJumpsBackward_QueuedTasksExecuteOnAccurateMonotonicIntervals() {
            // Arrange
            FakeTimeProvider fakeTime = new();
            ClockSkewTimeProvider timeProvider = new(fakeTime);
            LeakyBucketQueueRateLimiter limiter = new(capacity: 2, period: TimeSpan.FromSeconds(2), timeProvider: timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;
            string key = "leaky_ntp_queued";

            await limiter.TryAcquireAsync(key, cost: 1, ct);
            ValueTask<RateLimitDecision> queuedTask = limiter.TryAcquireAsync(key, cost: 1, ct);
            Assert.False(queuedTask.IsCompleted);

            // Act
            timeProvider.WallClockOffset = TimeSpan.FromHours(-1);
            fakeTime.Advance(TimeSpan.FromSeconds(1));
            RateLimitDecision queuedResult = await queuedTask;

            // Assert
            Assert.True(queuedResult.IsAllowed);
        }
    }

    private sealed class QueueClock : TimeProvider {
        private readonly FakeTimeProvider _clock = new();
        private readonly List<TimeSpan> _scheduledDelays = [];
        private CancellationTokenSource? _cancelOnSample;

        public IReadOnlyList<TimeSpan> ScheduledDelays => this._scheduledDelays;
        public override long TimestampFrequency => this._clock.TimestampFrequency;
        public void CancelOnNextSample(CancellationTokenSource source) => this._cancelOnSample = source;
        public override long GetTimestamp() {
            Interlocked.Exchange(ref this._cancelOnSample, null)?.Cancel();
            return this._clock.GetTimestamp();
        }
        public override DateTimeOffset GetUtcNow() => this._clock.GetUtcNow();
        public void Advance(TimeSpan duration) => this._clock.Advance(duration);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            this._scheduledDelays.Add(dueTime);
            return this._clock.CreateTimer(callback, state, dueTime, period);
        }
    }

}