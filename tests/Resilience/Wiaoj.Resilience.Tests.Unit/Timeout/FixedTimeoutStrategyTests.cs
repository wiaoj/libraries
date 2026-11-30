using Microsoft.Extensions.Time.Testing;
using DotNetTimeout = System.Threading.Timeout;

namespace Wiaoj.Resilience.Tests.Unit.Timeout;

[Trait("Category", "Unit")]
[Trait("Component", "Resilience")]
[Trait("Feature", "Timeout")]
public sealed class FixedTimeoutStrategyTests {

    public sealed class TheConstructorValidation {

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        public void GivenZeroOrNegativeTimeout_ThrowsArgumentOutOfRangeException(long invalidTicks) {
            // Arrange & Act & Assert
            Assert.ThrowsAny<ArgumentOutOfRangeException>(() => new FixedTimeoutStrategy(TimeSpan.FromTicks(invalidTicks)));
        }

        [Fact]
        public void GivenNullTimeProvider_ThrowsArgumentNullException() {
            // Arrange & Act & Assert
            Assert.ThrowsAny<ArgumentNullException>(() => new FixedTimeoutStrategy(TimeSpan.FromSeconds(1), null!));
        }
    }

    private sealed class DispatchedTimerProvider : TimeProvider {
        private TimerCallback? _callback;
        private object? _state;

        public bool IsDisposed { get; private set; }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
            this._callback = callback;
            this._state = state;
            return new TestTimer(this);
        }

        // Disposal cannot recall a callback that has already been dispatched.
        public void RunDispatchedCallback() => this._callback!(this._state);

        private sealed class TestTimer(DispatchedTimerProvider owner) : ITimer {
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

            public void Dispose() => owner.IsDisposed = true;

            public ValueTask DisposeAsync() {
                this.Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    public sealed class TheExecutionBoundary {
        [Fact]
        public async Task StatefulOverloads_UseTheSuppliedStateAndDeadline() {
            FakeTimeProvider time = new();
            ITimeoutStrategy strategy = new FixedTimeoutStrategy(TimeSpan.FromSeconds(2), time);
            var ct = TestContext.Current.CancellationToken;
            List<int> calls = [];

            int result = await strategy.ExecuteAsync("result", (Value: 7, Calls: calls), static (state, token) => {
                token.ThrowIfCancellationRequested();
                state.Calls.Add(state.Value);
                return ValueTask.FromResult(state.Value);
            }, ct);
            Assert.Equal(7, result);
            await strategy.ExecuteAsync("completion", calls, static (state, _) => {
                state.Add(9);
                return ValueTask.CompletedTask;
            }, ct);
            Assert.Equal([7, 9], calls);

            Task slow = strategy.ExecuteAsync("timeout", DotNetTimeout.InfiniteTimeSpan,
                static (delay, token) => new ValueTask(Task.Delay(delay, token)), ct).AsTask();
            time.Advance(TimeSpan.FromSeconds(3));
            await Assert.ThrowsAsync<TimeoutException>(() => slow);
        }

        [Fact]
        public async Task StatefulOverloads_AdaptAnExistingTimeoutImplementation() {
            ITimeoutStrategy strategy = new LegacyTimeoutStrategy();
            var ct = TestContext.Current.CancellationToken;
            List<int> calls = [];
            Assert.Equal(3, await strategy.ExecuteAsync("legacy", 3, static (value, _) => ValueTask.FromResult(value), ct));
            await strategy.ExecuteAsync("legacy", calls, static (values, _) => {
                values.Add(3);
                return ValueTask.CompletedTask;
            }, ct);
            Assert.Equal([3], calls);
        }

        private sealed class LegacyTimeoutStrategy : ITimeoutStrategy {
            public ValueTask<TResult> ExecuteAsync<TResult>(string key,
                Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) =>
                operation(cancellationToken);

            public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation,
                CancellationToken cancellationToken = default) => operation(cancellationToken);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task ExecuteAsync_WhenDispatchedTimerFinishesAfterOperation_DoesNotThrow(
            bool returnsResult, bool hasCallerToken) {
            DispatchedTimerProvider timeProvider = new();
            FixedTimeoutStrategy strategy = new(TimeSpan.FromSeconds(2), timeProvider);
            CancellationToken ct = hasCallerToken ? TestContext.Current.CancellationToken : CancellationToken.None;

            if(returnsResult) {
                int value = await strategy.ExecuteAsync("completed", _ => ValueTask.FromResult(7), ct);
                Assert.Equal(7, value);
            }
            else {
                await strategy.ExecuteAsync("completed", _ => ValueTask.CompletedTask, ct);
            }

            Assert.True(timeProvider.IsDisposed);
            timeProvider.RunDispatchedCallback();
        }


        [Fact]
        public async Task ExecuteAsync_WhenOperationCompletesWithinDeadline_ReturnsResultSuccessfully() {
            // Arrange
            FakeTimeProvider timeProvider = new();
            FixedTimeoutStrategy strategy = new(TimeSpan.FromSeconds(5), timeProvider);
            CancellationToken ct = TestContext.Current.CancellationToken;

            // Act
            string result = await strategy.ExecuteAsync(
                "fast_operation",
                async token => {
                    await Task.Yield();
                    return "success";
                },
                ct);

            // Assert
            Assert.Equal("success", result);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public async Task ExecuteAsync_WhenOperationExceedsDeadline_ThrowsTimeoutException(
            bool returnsResult, bool hasCallerToken) {
            // Arrange
            FakeTimeProvider timeProvider = new();
            FixedTimeoutStrategy strategy = new(TimeSpan.FromSeconds(2), timeProvider);
            CancellationToken ct = hasCallerToken ? TestContext.Current.CancellationToken : CancellationToken.None;

            // Act & Assert
            Task executionTask = returnsResult
                ? strategy.ExecuteAsync("slow_operation", async token => {
                    await Task.Delay(DotNetTimeout.InfiniteTimeSpan, token);
                    return true;
                }, ct).AsTask()
                : strategy.ExecuteAsync("slow_operation",
                    token => new ValueTask(Task.Delay(DotNetTimeout.InfiniteTimeSpan, token)), ct).AsTask();

            timeProvider.Advance(TimeSpan.FromSeconds(3));

            await Assert.ThrowsAsync<TimeoutException>(() => executionTask);
        }

        [Fact]
        public async Task ExecuteAsync_WhenCallerCancelsBeforeDeadline_ThrowsOperationCanceledException() {
            // Arrange
            FakeTimeProvider timeProvider = new();
            FixedTimeoutStrategy strategy = new(TimeSpan.FromSeconds(10), timeProvider);
            using CancellationTokenSource callerCts = new();

            // Act & Assert
            Task executionTask = strategy.ExecuteAsync(
                "cancelled_operation",
                async token => {
                    await Task.Delay(DotNetTimeout.InfiniteTimeSpan, token);
                    return true;
                },
                callerCts.Token).AsTask();

            await callerCts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => executionTask);
        }
    }
}
