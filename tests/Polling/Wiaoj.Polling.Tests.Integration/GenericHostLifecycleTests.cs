using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Wiaoj.Polling.Tests.Integration;

public sealed class GenericHostLifecycleTests {
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Failed_initializer_never_ticks_or_starts_wake_source_even_when_disposed() {
        var probe = new Probe();
        using CancellationTokenSource timeout = new(Deadline);
        using(IHost host = BuildHost(probe, fail: true)) {
            Task start = host.StartAsync(timeout.Token);
            await probe.InitializerEntered.Task.WaitAsync(timeout.Token);
            Assert.False(probe.Tick.Task.IsCompleted);
            Assert.False(probe.WakeStarted.Task.IsCompleted);
            probe.ReleaseInitializer.SetResult();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => start.WaitAsync(timeout.Token));
            Assert.Equal("fixture initializer failed", failure.Message);
        }
        Assert.False(probe.Tick.Task.IsCompleted);
        Assert.False(probe.WakeStarted.Task.IsCompleted);
    }

    [Fact]
    public async Task Successful_host_starts_polling_and_stop_drains_active_wake_source() {
        var probe = new Probe();
        using CancellationTokenSource timeout = new(Deadline);
        using IHost host = BuildHost(probe, fail: false);
        Task start = host.StartAsync(timeout.Token);
        await probe.InitializerEntered.Task.WaitAsync(timeout.Token);
        Assert.False(probe.Tick.Task.IsCompleted);
        Assert.False(probe.WakeStarted.Task.IsCompleted);
        probe.ReleaseInitializer.SetResult();
        await start.WaitAsync(timeout.Token);
        Assert.True(await probe.Tick.Task.WaitAsync(timeout.Token));
        Assert.True(await probe.WakeStarted.Task.WaitAsync(timeout.Token));
        await host.StopAsync(timeout.Token);
        Assert.True(probe.WakeStopped.Task.IsCompletedSuccessfully);
    }

    private static IHost BuildHost(Probe probe, bool fail) {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddSingleton(probe);
        builder.Services.AddPolling(polling => {
            polling.AddWakeSource<TestWakeSource>();
            polling.AddPoller("fixture", Poll, options => options.IdleMin = options.MaxSleep = TimeSpan.FromSeconds(20));
        });
        builder.Services.AddHostedService(_ => new Initializer(probe, fail));
        IHost host = builder.Build();
        probe.Lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        return host;

        ValueTask<PollResult> Poll(CancellationToken _) {
            probe.Tick.TrySetResult(probe.Lifetime!.ApplicationStarted.IsCancellationRequested);
            return ValueTask.FromResult(PollResult.Idle);
        }
    }

    private sealed class Probe {
        public IHostApplicationLifetime? Lifetime { get; set; }
        public TaskCompletionSource InitializerEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseInitializer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Tick { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> WakeStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WakeStopped { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Initializer(Probe probe, bool fail) : IHostedService {
        public async Task StartAsync(CancellationToken cancellationToken) {
            probe.InitializerEntered.SetResult();
            await probe.ReleaseInitializer.Task.WaitAsync(cancellationToken);
            if(fail) throw new InvalidOperationException("fixture initializer failed");
        }
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestWakeSource(Probe probe) : IWakeSource {
        public async Task RunAsync(IPollingControl control, CancellationToken cancellationToken) {
            probe.WakeStarted.TrySetResult(probe.Lifetime!.ApplicationStarted.IsCancellationRequested);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { probe.WakeStopped.TrySetResult(); }
        }
    }
}
