using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Wiaoj.Polling.Internal;

/// <summary>Poller mode runner: creates a new DI scope per tick and invokes <see cref="IPoller"/>.</summary>
internal sealed class PollerRunner : PollRunner {
    private readonly IServiceProvider _root;
    private readonly IServiceScopeFactory _scopes;
    private readonly PollOptions _options;
    private readonly Func<IServiceProvider, IPoller> _resolve;
    private IPoller? _poller;
    private TimeSpan _idle = TimeSpan.Zero;

    public PollerRunner(string name, PollOptions options, PollingContext context, Func<IServiceProvider, IPoller> resolve)
        : base(name, options, context) {
        _root = context.Services;
        _scopes = _root.GetRequiredService<IServiceScopeFactory>();
        _options = options;
        _resolve = resolve;
    }

    protected override Task OnStartAsync(CancellationToken ct) {
        _poller = _resolve(_root);
        return Task.CompletedTask;
    }

    protected override async Task OnBecameLeaderAsync(CancellationToken ct) {
        if(_poller is IPollerLifecycle lifecycle) {
            await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
            await lifecycle.OnBecameLeaderAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
        }
    }

    protected override async Task OnLeadershipLostAsync() {
        _idle = TimeSpan.Zero;
        if(_poller is IPollerLifecycle lifecycle)
            await lifecycle.OnLostLeaderAsync(CancellationToken.None).ConfigureAwait(false);
    }

    protected override void ResetIdleBackoff() => _idle = TimeSpan.Zero;

    protected override TimeSpan ResolveActiveDelay() => Jit(_options.ActiveInterval, TimeSpan.FromMilliseconds(1));

    protected override TimeSpan ResolveIdleDelay() {
        long nextTicks = _idle == TimeSpan.Zero
            ? _options.IdleMin.Ticks
            : (_idle.Ticks > _options.MaxSleep.Ticks / 2
                ? _options.MaxSleep.Ticks
                : _idle.Ticks * 2);

        _idle = TimeSpan.FromTicks(Math.Min(nextTicks, _options.MaxSleep.Ticks));
        TimeSpan d = Jit(_idle, TimeSpan.FromMilliseconds(1));
        return d > _options.MaxSleep ? _options.MaxSleep : d;
    }

    protected override TimeSpan ClampAtDelay(TimeSpan delay) {
        return delay > _options.MaxSleep ? _options.MaxSleep : delay;
    }

    protected override async Task<PollResult> TickAsync(CancellationToken ct) {
        if(_options.CancelActiveTickOnShutdown) {
            await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
            return await _poller!.PollAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
        }

        // Cancels immediately on leadership loss; waits up to ShutdownGracePeriod on host shutdown.
        using CancellationTokenSource tickCts = CancellationTokenSource.CreateLinkedTokenSource(LeadershipToken);
        Task<PollResult> tickTask = RunScopedPollAsync(tickCts.Token);

        using CancellationTokenSource graceDoneCts = new();
        using CancellationTokenRegistration stopReg = ct.Register(
            state => ((PollerRunner)state!).ScheduleGraceCancel(tickTask, tickCts, graceDoneCts),
            this);

        try {
            return await tickTask.WaitAsync(graceDoneCts.Token).ConfigureAwait(false);
        } catch(OperationCanceledException) when(graceDoneCts.IsCancellationRequested && ct.IsCancellationRequested) {
            throw new OperationCanceledException(ct);
        }
    }

    private async Task<PollResult> RunScopedPollAsync(CancellationToken ct) {
        await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
        return await _poller!.PollAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
    }

    private void ScheduleGraceCancel(
        Task tickTask,
        CancellationTokenSource tickCts,
        CancellationTokenSource graceDoneCts) {
        _ = CancelAfterGraceAsync(tickTask, tickCts, graceDoneCts);
    }

    private async Task CancelAfterGraceAsync(
        Task tickTask,
        CancellationTokenSource tickCts,
        CancellationTokenSource graceDoneCts) {
        try {
            if(LeadershipToken.IsCancellationRequested) {
                await AwaitUnwindOrDetachAsync(tickTask, graceDoneCts, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                return;
            }

            if(_options.ShutdownGracePeriod != TimeSpan.Zero) {
                try {
                    await tickTask.WaitAsync(_options.ShutdownGracePeriod, TimeProvider, HostShutdownToken).ConfigureAwait(false);
                    return;
                } catch(TimeoutException) {
                    Logger.LogWarning("'{Poller}' active tick grace period expired at shutdown; cancelling.", Name);
                } catch(OperationCanceledException) when(HostShutdownToken.IsCancellationRequested) {
                    Logger.LogWarning("'{Poller}' host ShutdownTimeout reached; cancelling active tick.", Name);
                    await tickCts.CancelAsync().ConfigureAwait(false);
                    await AwaitUnwindOrDetachAsync(tickTask, graceDoneCts, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    return;
                } catch {
                    return;
                }
            }

            await tickCts.CancelAsync().ConfigureAwait(false);
            await AwaitUnwindOrDetachAsync(tickTask, graceDoneCts, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        } catch(ObjectDisposedException) {
            // Tick completed and CTS instances were already disposed.
        } catch(Exception ex) {
            Logger.LogError(ex, "'{Poller}' failed while cancelling active tick on shutdown.", Name);
        }
    }

    private async Task AwaitUnwindOrDetachAsync(
        Task tickTask,
        CancellationTokenSource graceDoneCts,
        TimeSpan unwindWindow) {
        try {
            await tickTask.WaitAsync(unwindWindow, TimeProvider).ConfigureAwait(false);
        } catch(TimeoutException) {
            Logger.LogWarning("'{Poller}' cancelled active tick did not unwind within {Window}; detaching.", Name, unwindWindow);
            await graceDoneCts.CancelAsync().ConfigureAwait(false);
        } catch {
            // Tick completed, faulted, or cancelled within the unwind window.
        }
    }
}
