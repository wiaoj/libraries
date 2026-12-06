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

    [Fact]
    public async Task Generic_host_deadline_is_not_blocked_by_a_wake_cancellation_callback() {
        var probe = new Probe { HoldWakeCancellation = true };
        using CancellationTokenSource timeout = new(Deadline);
        using IHost host = BuildHost(probe, fail: false, shutdownTimeout: TimeSpan.FromMilliseconds(250));
        Task? stop = null;
        try {
            probe.ReleaseInitializer.SetResult();
            await host.StartAsync(timeout.Token);
            Assert.True(await probe.WakeStarted.Task.WaitAsync(timeout.Token));

            // Observe StopAsync from another thread: the regression blocks synchronously on entry.
            stop = Task.Run(() => host.StopAsync(CancellationToken.None), CancellationToken.None);
            await probe.WakeCancellationEntered.Task.WaitAsync(timeout.Token);
            await stop.WaitAsync(timeout.Token);
            Assert.False(probe.WakeCancellationExited.Task.IsCompleted);
        }
        finally {
            probe.ReleaseWakeCancellation.TrySetResult();
            if(stop is not null) {
                using CancellationTokenSource cleanup = new(Deadline);
                await stop.WaitAsync(cleanup.Token);
            }
        }

        await probe.WakeCancellationExited.Task.WaitAsync(timeout.Token);
        await probe.WakeStopped.Task.WaitAsync(timeout.Token);
    }

    private static IHost BuildHost(Probe probe, bool fail, TimeSpan? shutdownTimeout = null) {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddSingleton(probe);
        if(shutdownTimeout is TimeSpan budget)
            builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = budget);
        builder.Services.AddPolling(polling => {
            polling.AddWakeSource<TestWakeSource>();
            polling.AddPoller("fixture", Poll, options => options.IdleMin = options.MaxSleep = TimeSpan.FromSeconds(20));
        });
        builder.Services.AddHostedService(_ => new Initializer(probe, fail));
        IHost host = builder.Build();
        probe.Lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
        return host;

        ValueTask<PollResult> Poll(CancellationToken _) {
            probe.Tick.TrySetResult(probe.Lifetime.ApplicationStarted.IsCancellationRequested);
            return ValueTask.FromResult(PollResult.Idle);
        }
    }

    private sealed class Probe {
        private IHostApplicationLifetime? _lifetime;
        public IHostApplicationLifetime Lifetime {
            get => _lifetime ?? throw new InvalidOperationException("The fixture host is not built.");
            set => _lifetime = value;
        }
        public bool HoldWakeCancellation { get; init; }
        public TaskCompletionSource WakeCancellationEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseWakeCancellation { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource WakeCancellationExited { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
            using CancellationTokenRegistration registration = probe.HoldWakeCancellation
                ? cancellationToken.Register(() => {
                    probe.WakeCancellationEntered.TrySetResult();
                    try { probe.ReleaseWakeCancellation.Task.GetAwaiter().GetResult(); }
                    finally { probe.WakeCancellationExited.TrySetResult(); }
                })
                : default;
            probe.WakeStarted.TrySetResult(probe.Lifetime.ApplicationStarted.IsCancellationRequested);
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { probe.WakeStopped.TrySetResult(); }
        }
    }
}
