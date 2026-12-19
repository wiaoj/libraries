using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Resilience.Tests.Unit.Configuration;

public sealed class ResiliencePipelineFactoryLifetimeTests {
    private static readonly TimeSpan SafetyTimeout = TimeSpan.FromSeconds(5);
    private sealed class Policy;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Contended_first_lookup_runs_only_the_published_factory(bool typed) {
        for(int round = 0; round < 50; round++) {
            await AssertSinglePublicationAsync(typed);
        }
    }

    private static async Task AssertSinglePublicationAsync(bool typed) {
        CancellationToken ct = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        var firstBuildStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCalling = new TaskCompletionSource<Thread>(TaskCreationOptions.RunContinuationsAsynchronously);
        int builds = 0;
        IResiliencePipeline Build(IServiceProvider _) {
            Interlocked.Increment(ref builds);
            firstBuildStarted.TrySetResult();
            if(!release.Wait(SafetyTimeout, ct)) {
                throw new TimeoutException("Test failed to release pipeline construction.");
            }

            return ResiliencePipeline.Builder.Build();
        }

        var services = new ServiceCollection();
        services.AddWiaojResilience(resilience => {
            resilience.AddPipelinePolicy(nameof(Policy), Build);
            resilience.AddPipelinePolicy<Policy>(Build);
        });
        using ServiceProvider provider = services.BuildServiceProvider();
        IResiliencePipelineFactory factory = provider.GetRequiredService<IResiliencePipelineFactory>();
        IResiliencePipeline Resolve() => typed ? factory.Create<Policy>() : factory.Create(nameof(Policy));

        Task<IResiliencePipeline> first = Task.Factory.StartNew(Resolve, ct,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Task<IResiliencePipeline>? second = null;
        Exception? observationFailure = null;
        try {
            await firstBuildStarted.Task.WaitAsync(SafetyTimeout, ct);
            second = Task.Factory.StartNew(() => {
                secondCalling.TrySetResult(Thread.CurrentThread);
                return Resolve();
            }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Thread contender = await secondCalling.Task.WaitAsync(SafetyTimeout, ct);
            // Only the synchronous factory lookup follows this signal. Before release,
            // the thread blocks either in a duplicate user factory (old) or at
            // the already-running publication (fixed).
            Assert.True(SpinWait.SpinUntil(
                () => second.IsCompleted || (contender.ThreadState & ThreadState.WaitSleepJoin) != 0,
                SafetyTimeout), "Second lookup did not settle or block at publication.");
            Assert.False(second.IsCompleted);
            Assert.Equal(1, Volatile.Read(ref builds));
        } catch(Exception error) {
            observationFailure = error;
            throw;
        } finally {
            release.Set();
            try {
                Task drain = second is null ? first : Task.WhenAll(first, second);
                await drain.WaitAsync(SafetyTimeout);
            } catch(Exception cleanupFailure) when(observationFailure is not null) {
                observationFailure.Data["PipelineFactoryTestCleanupFailure"] = cleanupFailure;
            }
        }

        Assert.Same(await first, await second!);
        Assert.Equal(1, builds);
    }

    [Fact]
    public void Failed_initialization_does_not_poison_scope_or_change_a_resolved_pipeline() {
        int attempts = 0;
        var failure = new InvalidOperationException("Unable to initialize named pipeline.");
        var services = new ServiceCollection();
        services.AddWiaojResilience(resilience => {
            resilience.AddPipelinePolicy(nameof(Policy), _ => ++attempts == 1
                ? throw failure
                : ResiliencePipeline.Builder.AddRetry().Build());
            resilience.AddPipeline<Policy>(pipeline => pipeline.AddTimeout(TimeSpan.FromSeconds(2)));
        });
        using ServiceProvider provider = services.BuildServiceProvider();
        IResiliencePipelineFactory factory = provider.GetRequiredService<IResiliencePipelineFactory>();
        IResiliencePipeline<Policy> typedWrapper = provider.GetRequiredService<IResiliencePipeline<Policy>>();
        IResiliencePipeline typed = factory.Create<Policy>();

        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => factory.Create(nameof(Policy))));
        IResiliencePipeline recovered = factory.Create(nameof(Policy));
        Assert.Same(recovered, factory.Create(nameof(Policy)));
        Assert.NotSame(recovered, typed);
        Assert.Same(typed, factory.Create<Policy>());
        Assert.True(typedWrapper.TryDescribeSteps(out IReadOnlyList<ResiliencePipelineStepDescription> steps));
        Assert.Equal(ResiliencePipelineStepKind.Timeout, Assert.Single(steps).Kind);
        Assert.Equal(2, attempts);
    }
    [Fact]
    public void Recursive_lookup_cannot_remove_a_successfully_published_outer_pipeline() {
        var services = new ServiceCollection();
        int builds = 0;
        services.AddWiaojResilience(resilience =>
            resilience.AddPipelinePolicy("recursive", sp => {
                builds++;
                IResiliencePipelineFactory factory = sp.GetRequiredService<IResiliencePipelineFactory>();
                Assert.Throws<InvalidOperationException>(() => factory.Create("recursive"));
                return ResiliencePipeline.Builder.Build();
            }));
        using ServiceProvider provider = services.BuildServiceProvider();
        IResiliencePipelineFactory factory = provider.GetRequiredService<IResiliencePipelineFactory>();
        Assert.Same(factory.Create("recursive"), factory.Create("recursive"));
        Assert.Equal(1, builds);
    }

    [Fact]
    public void Failed_typed_initialization_can_be_retried_without_replacing_a_named_scope() {
        int attempts = 0;
        var error = new InvalidOperationException("Temporary typed initialization error.");
        var services = new ServiceCollection();
        services.AddWiaojResilience(resilience => {
            resilience.AddPipeline(nameof(Policy), pipeline => pipeline.AddRetry());
            resilience.AddPipelinePolicy<Policy>(_ => ++attempts == 1
                ? throw error
                : ResiliencePipeline.Builder.Build());
        });
        using ServiceProvider provider = services.BuildServiceProvider();
        IResiliencePipelineFactory factory = provider.GetRequiredService<IResiliencePipelineFactory>();
        IResiliencePipeline named = factory.Create(nameof(Policy));

        Assert.Same(error, Assert.Throws<InvalidOperationException>(() => factory.Create<Policy>()));
        IResiliencePipeline recovered = factory.Create<Policy>();
        Assert.Same(recovered, factory.Create<Policy>());
        Assert.Same(named, factory.Create(nameof(Policy)));
        Assert.Equal(2, attempts);
    }
}
