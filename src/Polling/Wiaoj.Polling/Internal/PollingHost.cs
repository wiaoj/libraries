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

    private readonly object _lifecycle = new();
    private readonly CancellationTokenSource _hostDeadlineCts = new();
    private readonly CancellationTokenSource _stoppingCts = new();
    private Task _execution = Task.CompletedTask;
    private Task? _drainTask;
    private Task? _deadlineCancellation;
    private bool _started;
    private bool _disposeRequested;
    private bool _signalsClosed;

    public Task StartAsync(CancellationToken cancellationToken) {
        lock(_lifecycle) {
            if(_started || _drainTask is not null || _disposeRequested) return Task.CompletedTask;

            _started = true;
            CancellationToken stop = _stoppingCts.Token;
            CancellationToken hostDeadline = _hostDeadlineCts.Token;
            _execution = Task.Run(() => RunWhenStartedAsync(stop, hostDeadline, cancellationToken));
        }
        return Task.CompletedTask;
    }

    private async Task RunWhenStartedAsync(CancellationToken stop, CancellationToken hostDeadline, CancellationToken startup) {
        // Generic Host cancels ApplicationStopping synchronously before calling StopAsync.
        // Only the startup wait, never the token passed to user work, may be linked to it.
        using(var waiting = CancellationTokenSource.CreateLinkedTokenSource(stop, startup,
            lifetime?.ApplicationStopping ?? CancellationToken.None)) {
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

        if(stop.IsCancellationRequested || lifetime?.ApplicationStopping.IsCancellationRequested == true) return;

        var tasks = new List<Task>();
        foreach(PollRunner runner in control.Runners)
            tasks.Add(Task.Run(() => RunRunnerAsync(runner, stop, hostDeadline), CancellationToken.None));
        foreach(IWakeSource source in wakeSources)
            tasks.Add(RunWakeSourceAsync(source, stop));
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken cancellationToken) {
        // Trigger _hostDeadlineCts when HostOptions.ShutdownTimeout expires.
        using CancellationTokenRegistration reg = cancellationToken.Register(SignalDeadline);

        Task all;
        lock(_lifecycle) { all = BeginDrain(); }
        try {
            await all.WaitAsync(cancellationToken).ConfigureAwait(false);
        } catch(OperationCanceledException) when(cancellationToken.IsCancellationRequested) {
            // WaitAsync can resume before the other cancellation registration runs.
            // Signal the deadline before this method unregisters that callback.
            SignalDeadline();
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

    // Called under _lifecycle: start, stop and dispose share one execution/cancellation pair.
    private Task BeginDrain() => _drainTask ??= Task.WhenAll(_execution, _stoppingCts.CancelAsync());

    private void SignalDeadline() {
        lock(_lifecycle) {
            if(_signalsClosed) return;
            _deadlineCancellation ??= _hostDeadlineCts.CancelAsync();
            PollRunner.ObserveFault(_deadlineCancellation);
        }
    }

    public void Dispose() {
        Task drain;
        lock(_lifecycle) {
            if(_disposeRequested) return;
            _disposeRequested = true;
            drain = BeginDrain();
        }

        // Detached callbacks may still be running; keep the CTS instances alive until they finish.
        _ = DisposeSignalsAfterDrainAsync(drain);
    }

    private async Task DisposeSignalsAfterDrainAsync(Task drain) {
        try { await drain.ConfigureAwait(false); } catch(Exception) { /* The drain fault is observed. */ }

        Task deadlineCancellation;
        lock(_lifecycle) {
            _signalsClosed = true;
            deadlineCancellation = _deadlineCancellation ?? Task.CompletedTask;
        }

        try { await deadlineCancellation.ConfigureAwait(false); }
        catch(Exception) { /* The deadline cancellation fault is observed. */ }
        finally {
            _stoppingCts.Dispose();
            _hostDeadlineCts.Dispose();
        }
    }
}
