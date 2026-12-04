using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Diagnostics;

namespace Wiaoj.Polling.Tests.Unit.Infrastructure;

internal sealed class PollingTestHarness : IAsyncDisposable {
    private readonly IHostedService[] _hostedServices;
    private bool _started;
    private bool _stopped;

    private PollingTestHarness(ServiceProvider provider, TestClock clock) {
        Services = provider;
        Clock = clock;
        _hostedServices = [.. provider.GetServices<IHostedService>()];
    }

    public ServiceProvider Services { get; }
    public TestClock Clock { get; }
    public IPollingControl Control => Services.GetRequiredService<IPollingControl>();
    public IItemPollingControl ItemControl => Services.GetRequiredService<IItemPollingControl>();

    public static PollingTestHarness Create(
        Action<IPollingBuilder> configurePolling,
        Action<IServiceCollection>? configureServices = null) {
        TestClock clock = new();
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        configureServices?.Invoke(services);
        services.AddWiaojPolling(configurePolling);

        return new PollingTestHarness(services.BuildServiceProvider(), clock);
    }

    public async Task StartAsync(CancellationToken ct = default) {
        if(_started) return;
        foreach(IHostedService svc in _hostedServices)
            await svc.StartAsync(ct);
        _started = true;
    }

    public async Task StopAsync(CancellationToken ct = default) {
        if(!_started || _stopped) return;
        _stopped = true;
        foreach(IHostedService svc in _hostedServices)
            await svc.StopAsync(ct);
    }

    public async Task AdvanceToSleepAsync(string pollerName, TimeSpan delta) {
        await WaitUntilAsync(() => Control.GetStatus(pollerName).State == PollerState.Sleeping);
        long before = Clock.TimerCreatedCount;
        // Ensure timer registration has occurred if state transitioned immediately before Task.Delay
        if(before == 0) await Clock.WaitForNewTimerAsync(0);
        Clock.Advance(delta);
        await Task.Yield();
    }

    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null) {
        TimeSpan limit = timeout ?? TimeSpan.FromSeconds(5);
        long start = Stopwatch.GetTimestamp();
        while(!condition()) {
            if(Stopwatch.GetElapsedTime(start) > limit)
                throw new TimeoutException($"Condition was not met within {limit}.");
            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync() {
        await StopAsync();
        await Services.DisposeAsync();
    }
}
