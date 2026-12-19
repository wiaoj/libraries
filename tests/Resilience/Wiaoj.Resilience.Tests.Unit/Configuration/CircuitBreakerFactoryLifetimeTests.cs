using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Resilience.Tests.Unit.Configuration;

public sealed class CircuitBreakerFactoryLifetimeTests {
    private static readonly TimeSpan Safety = TimeSpan.FromSeconds(5);
    private sealed class Policy;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contended_named_and_typed_resolution_constructs_one_breaker(bool useTypedContender) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        for(int round = 0; round < 50; round++) {
            using ManualResetEventSlim release = new();
            TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<Thread> secondCalling = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int builds = 0;
            ServiceCollection services = new();
            services.AddWiaojResilience(resilience => resilience.AddPolicy(nameof(Policy), _ => {
                Interlocked.Increment(ref builds);
                firstStarted.TrySetResult();
                if(!release.Wait(Safety, ct)) {
                    throw new TimeoutException("Circuit factory was not released.");
                }
                return new TestBreaker();
            }));
            using ServiceProvider provider = services.BuildServiceProvider();
            ICircuitBreakerFactory factory = provider.GetRequiredService<ICircuitBreakerFactory>();
            ICircuitBreaker<Policy> typed = provider.GetRequiredService<ICircuitBreaker<Policy>>();
            Task<ICircuitBreaker> first = Task.Factory.StartNew(
                () => factory.Create(nameof(Policy)), ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Task<CircuitState>? second = null;
            Exception? primary = null;
            try {
                await firstStarted.Task.WaitAsync(Safety, ct);
                second = Task.Factory.StartNew(() => {
                    secondCalling.TrySetResult(Thread.CurrentThread);
                    ICircuitBreaker breaker = useTypedContender ? typed : factory.Create(nameof(Policy));
                    return breaker.GetStateAsync("fixture", ct).GetAwaiter().GetResult();
                }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Thread contender = await secondCalling.Task.WaitAsync(Safety, ct);

                // After its signal the second thread only performs synchronous resolution; it either
                // waits at the already-published entry or blocks in a second user factory (the bug).
                Assert.True(SpinWait.SpinUntil(
                    () => second.IsCompleted || (contender.ThreadState & ThreadState.WaitSleepJoin) != 0,
                    Safety), "The competing lookup did not enter publication.");
                Assert.False(second.IsCompleted);
                Assert.Equal(1, Volatile.Read(ref builds));
            } catch(Exception error) {
                primary = error;
                throw;
            } finally {
                release.Set();
                try {
                    Task drain = second is null ? first : Task.WhenAll(first, second);
                    // Thread release is independent of the cancellation already requested by the fixture.
                    await drain.WaitAsync(Safety, CancellationToken.None);
                } catch(Exception cleanup) when(primary is not null) {
                    primary.Data["CircuitFactoryDrain"] = cleanup;
                }
            }

            Assert.Same(await first, factory.Create(nameof(Policy)));
            Assert.Equal(CircuitState.Closed, await second!);
            Assert.Equal(1, builds);
        }
    }

    [Fact]
    public async Task The_same_typed_wrapper_retries_a_failed_named_factory_without_replacing_other_policies() {
        CancellationToken ct = TestContext.Current.CancellationToken;
        int attempts = 0;
        var failure = new InvalidOperationException("Fixture's first scoped construction failed.");
        TestBreaker other = new();
        ServiceCollection services = new();
        services.AddWiaojResilience(resilience => {
            resilience.AddPolicy(nameof(Policy), _ => ++attempts == 1 ? throw failure : new TestBreaker());
            resilience.AddPolicy("other", _ => other);
        });
        using ServiceProvider provider = services.BuildServiceProvider();
        ICircuitBreakerFactory factory = provider.GetRequiredService<ICircuitBreakerFactory>();
        ICircuitBreaker<Policy> typed = provider.GetRequiredService<ICircuitBreaker<Policy>>();

        Assert.Same(other, factory.Create("other"));
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            typed.GetStateAsync("fixture", ct).AsTask()));

        ICircuitBreaker recovered = factory.Create(nameof(Policy));
        Assert.Equal(CircuitState.Closed, await typed.GetStateAsync("fixture", ct));
        Assert.Same(other, factory.Create("other"));
        Assert.Same(recovered, factory.Create(nameof(Policy)));
        Assert.Equal(1, Assert.IsType<TestBreaker>(recovered).StateReads);
        Assert.Equal(2, attempts);
    }

    private sealed class TestBreaker : ICircuitBreaker {
        public int StateReads { get; private set; }

        public ValueTask<CircuitExecutionDecision> TryAcquireAsync(string key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(CircuitExecutionDecision.Allowed());

        public ValueTask<CircuitState> GetStateAsync(string key, CancellationToken cancellationToken = default) {
            this.StateReads++;
            return ValueTask.FromResult(CircuitState.Closed);
        }

        public ValueTask OnSuccessAsync(string key, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask OnFailureAsync(string key, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
