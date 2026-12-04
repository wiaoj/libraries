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
    private readonly List<Task> _tasks = [];
    private CancellationTokenSource? _stoppingCts;
    private Task? _drainTask;

    public Task StartAsync(CancellationToken cancellationToken) {
        _stoppingCts = new CancellationTokenSource();
        CancellationToken stop = _stoppingCts.Token;
        CancellationToken hostDeadline = _hostDeadlineCts.Token;

        foreach(PollRunner runner in control.Runners) {
            PollRunner r = runner;
            _tasks.Add(Task.Run(() => RunRunnerAsync(r, stop, hostDeadline), CancellationToken.None));
        }

        foreach(IWakeSource source in wakeSources)
            _tasks.Add(RunWakeSourceAsync(source, stop));

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken) {
        // Trigger _hostDeadlineCts when HostOptions.ShutdownTimeout expires.
        using CancellationTokenRegistration reg = cancellationToken.Register(
            static state => PollRunner.ObserveFault(((CancellationTokenSource)state!).CancelAsync()),
            _hostDeadlineCts);

        Task cancel = _stoppingCts?.CancelAsync() ?? Task.CompletedTask;
        Task all = _drainTask = Task.WhenAll(_tasks.Append(cancel));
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
        Task all = _drainTask ?? Task.WhenAll(_tasks);
        if(all.IsCompleted) {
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
