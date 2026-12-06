using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Wiaoj.Polling.Internal;

/// <summary>
/// Runs all poll runners and wake sources under a single hosted service.
/// Forwards the <c>HostOptions.ShutdownTimeout</c> token to each runner's shutdown path.
/// </summary>
internal sealed class PollingHost(
    PollingControl control,
    IEnumerable<IWakeSource> wakeSources,
    ILogger<PollingHost> logger,
    IHostApplicationLifetime? lifetime = null) : IHostedService, IDisposable {

    private readonly CancellationTokenSource _hostDeadlineCts = new();
    private Task _execution = Task.CompletedTask;
    private CancellationTokenSource? _stoppingCts;
    private Task? _drainTask;

    public Task StartAsync(CancellationToken cancellationToken) {
        _stoppingCts = lifetime is null ? new() : CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        CancellationToken stop = _stoppingCts.Token;
        CancellationToken hostDeadline = _hostDeadlineCts.Token;
        _execution = Task.Run(() => RunWhenStartedAsync(stop, hostDeadline, cancellationToken));
        return Task.CompletedTask;
    }

    private async Task RunWhenStartedAsync(CancellationToken stop, CancellationToken hostDeadline, CancellationToken startup) {
        using(var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop, startup)) {
            if(lifetime is not null) {
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
                try {
                    await started.Task.WaitAsync(waiting.Token).ConfigureAwait(false);
                } catch(OperationCanceledException) when(waiting.IsCancellationRequested) {
                    return;
                }
            }
            if(waiting.IsCancellationRequested) return;
        }

        var tasks = new List<Task>();
        foreach(PollRunner runner in control.Runners)
            tasks.Add(Task.Run(() => RunRunnerAsync(runner, stop, hostDeadline), CancellationToken.None));
        foreach(IWakeSource source in wakeSources)
            tasks.Add(RunWakeSourceAsync(source, stop));
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken) {
        // Trigger _hostDeadlineCts when HostOptions.ShutdownTimeout expires.
        using CancellationTokenRegistration reg = cancellationToken.Register(
            static state => PollRunner.ObserveFault(((CancellationTokenSource)state!).CancelAsync()),
            _hostDeadlineCts);

        Task cancel = _stoppingCts?.CancelAsync() ?? Task.CompletedTask;
        Task all = _drainTask = Task.WhenAll(_execution, cancel);
        try {
            await all.WaitAsync(cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            PollRunner.ObserveFault(all);
            logger.LogWarning("Polling host deadline reached; some callbacks may still be running.");
        }
    }

    private async Task RunRunnerAsync(PollRunner runner, CancellationToken stop, CancellationToken hostDeadline) {
        try {
            await runner.RunAsync(stop, hostDeadline).ConfigureAwait(false);
        } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
            // Normal shutdown.
        } catch(Exception ex) {
            logger.LogCritical(ex, "Poller '{Poller}' terminated with an unhandled error.", runner.Name);
            lifetime?.StopApplication();
            throw;
        }
    }

    private async Task RunWakeSourceAsync(IWakeSource source, CancellationToken stop) {
        string name = source.GetType().Name;

        while(!stop.IsCancellationRequested) {
            try {
                await source.RunAsync(control, stop).ConfigureAwait(false);
                return;
            } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
                return;
            } catch(Exception ex) {
                logger.LogError(ex, "Wake source '{Source}' failed; restarting in 5s.", name);
                try { await Task.Delay(TimeSpan.FromSeconds(5), stop).ConfigureAwait(false); } catch(OperationCanceledException) { return; }
            }
        }
    }

    public void Dispose() {
        Task cancel = _stoppingCts?.CancelAsync() ?? Task.CompletedTask;
        Task all = Task.WhenAll(_drainTask ?? _execution, cancel);
        if(all.IsCompleted) {
            _ = all.Exception;
            DisposeSignals();
        } else {
            // Detached, noncooperative callbacks can still unwind with these tokens.
            _ = all.ContinueWith(t => {
                _ = t.Exception;
                DisposeSignals();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private void DisposeSignals() {
        _stoppingCts?.Dispose();
        _hostDeadlineCts.Dispose();
    }
}
