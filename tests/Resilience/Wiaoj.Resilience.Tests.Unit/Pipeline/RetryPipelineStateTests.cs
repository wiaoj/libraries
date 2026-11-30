using Wiaoj.Resilience.Internal;

namespace Wiaoj.Resilience.Tests.Unit.Pipeline;

public sealed class RetryPipelineStateTests {
    [Fact]
    public void RetryStepPassesStateWithoutAllocatingPerCall() {
        var ct = TestContext.Current.CancellationToken;
        var step = new RetryPipelineStep(new StatefulPassthrough());
        Func<int, CancellationToken, ValueTask<int>> result = static (value, _) => ValueTask.FromResult(value);
        Func<int, CancellationToken, ValueTask> action = static (_, _) => ValueTask.CompletedTask;
        const int iterations = 1_000;

        int Execute() {
            int sum = 0;
            for(int i = 0; i < iterations; i++) {
                sum += step.ExecuteAsync("key", i, result, ct).GetAwaiter().GetResult();
                step.ExecuteAsync("key", i, action, ct).GetAwaiter().GetResult();
            }

            return sum;
        }

        _ = Execute();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int sum = Execute();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(iterations * (iterations - 1) / 2, sum);
        Assert.Equal(0, allocated);
    }

    private sealed class StatefulPassthrough : IRetryStrategy {
        public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
            Func<TState, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) =>
            operation(state, cancellationToken);

        public ValueTask ExecuteAsync<TState>(string key, TState state,
            Func<TState, CancellationToken, ValueTask> operation, CancellationToken cancellationToken = default) =>
            operation(state, cancellationToken);

        public ValueTask<TResult> ExecuteAsync<TResult>(string key,
            Func<CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The stateful retry overload was not used.");

        public ValueTask ExecuteAsync(string key, Func<CancellationToken, ValueTask> operation,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The stateful retry overload was not used.");

        public ValueTask<TResult> ExecuteAsync<TResult>(string key,
            Func<CancellationToken, ValueTask<TResult>> operation, Func<TResult, bool> shouldRetryResult,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public ValueTask<TResult> ExecuteAsync<TState, TResult>(string key, TState state,
            Func<TState, CancellationToken, ValueTask<TResult>> operation, Func<TResult, bool> shouldRetryResult,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
