using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Wiaoj.Extensions;
using Wiaoj.Primitives;

namespace Wiaoj.Polling.Internal;

/// <summary>Shared services required by poll runners.</summary>
internal sealed record PollingContext(
    IServiceProvider Services,
    ILeaderElector Elector,
    TimeProvider TimeProvider,
    PollingMetrics Metrics,
    ILoggerFactory LoggerFactory);

/// <summary>
/// Core execution loop for a single poller or item runner: handles sleep, wake, pause,
/// leader election, error backoff, telemetry, and PollResult interpretation.
/// </summary>
internal abstract class PollRunner {
    private static readonly TimeSpan MaxCtsTimeout = TimeSpan.FromDays(24);

    private readonly ILeaderElector _elector;
    private readonly Lock _wakeLock = new();
    private readonly Lock _statusLock = new();

    private bool _immediate;                    // true: run next tick without sleeping
    private bool _paused;                       // true: paused until Resume()
    private long _hintTicks = long.MaxValue;    // earliest WakeAt hint (UTC ticks)
    private CancellationTokenSource? _sleepCts; // active while inside SleepAsync
    private CancellationTokenSource? _pauseCts; // active while inside WaitIfPausedAsync
    private int _errors;                        // consecutive errors

    private PollerState _state = PollerState.Starting;
    private bool _isLeader;
    private DateTimeOffset? _lastTickStartedAt;
    private DateTimeOffset? _lastTickSucceededAt;
    private DateTimeOffset? _nextWakeAt;
    private PollKind? _lastResultKind;
    private string? _lastError;

    protected PollRunner(string name, PollOptionsBase options, PollingContext context) {
        Name = name;
        Options = options;
        TimeProvider = context.TimeProvider;
        Metrics = context.Metrics;
        _elector = context.Elector;
        Logger = context.LoggerFactory.CreateLogger($"Wiaoj.Polling.{name}");
    }

    public string Name { get; }
    protected PollOptionsBase Options { get; }
    protected TimeProvider TimeProvider { get; }
    protected PollingMetrics Metrics { get; }
    protected ILogger Logger { get; }
    protected DateTimeOffset Now => TimeProvider.GetUtcNow();

    /// <summary>Cancelled when leadership is lost (independent of host shutdown).</summary>
    protected CancellationToken LeadershipToken { get; private set; } = CancellationToken.None;

    /// <summary>Cancelled when <c>HostOptions.ShutdownTimeout</c> expires.</summary>
    protected CancellationToken HostShutdownToken { get; private set; } = CancellationToken.None;

    protected abstract Task<PollResult> TickAsync(CancellationToken ct);

    protected virtual Task OnStartAsync(CancellationToken ct) => Task.CompletedTask;
    protected virtual Task OnStopAsync(CancellationToken hostShutdownToken) => Task.CompletedTask;
    protected virtual Task OnBecameLeaderAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Called just before releasing the leadership lease and disposing <see cref="LeadershipToken"/>.
    /// Allows draining in-flight work while the distributed lock is still held during graceful shutdown.
    /// </summary>
    protected virtual Task OnReleasingLeadershipAsync(bool leadershipLost, CancellationToken hostShutdownToken) => Task.CompletedTask;

    protected virtual Task OnLeadershipLostAsync() => Task.CompletedTask;
    protected virtual void OnWake() { }
    protected virtual void OnWakeAt(DateTimeOffset at) { }

    protected virtual void ResetIdleBackoff() { }
    protected virtual TimeSpan ResolveActiveDelay() => Jit(Options.ErrorBackoff, TimeSpan.FromMilliseconds(1));
    protected virtual TimeSpan ResolveIdleDelay() => Jit(Options.ErrorBackoff, TimeSpan.FromMilliseconds(1));
    protected virtual TimeSpan ClampAtDelay(TimeSpan delay) => delay;
    protected virtual (int? HeapCount, int? InflightCount) GetItemCounts() => (null, null);

    internal virtual void Invalidate(object key, bool refresh) {
        throw new InvalidOperationException($"'{Name}' is not in item mode; Invalidate cannot be used.");
    }

    // ---- external controls ----

    public void Wake() {
        OnWake();
        Poke();
    }

    public void WakeAt(DateTimeOffset at) {
        OnWakeAt(at);
        long t = at.UtcTicks;
        long nowTicks = Now.UtcTicks;
        CancellationTokenSource? toCancel = null;

        lock(_wakeLock) {
            if(t <= nowTicks) {
                _immediate = true;
                toCancel = _sleepCts;
            } else if(t < _hintTicks) {
                _hintTicks = t;
                toCancel = _sleepCts;
            }
        }

        CancelCts(toCancel);
    }

    public void Pause() {
        CancellationTokenSource? toCancel;
        lock(_wakeLock) {
            if(_paused) return;
            _paused = true;
            toCancel = _sleepCts;
        }
        CancelCts(toCancel);
        Logger.LogInformation("'{Poller}' paused.", Name);
    }

    public void Resume() {
        CancellationTokenSource? toCancel;
        lock(_wakeLock) {
            if(!_paused) return;
            _paused = false;
            _immediate = true;
            toCancel = _pauseCts;
        }
        CancelCts(toCancel);
        Logger.LogInformation("'{Poller}' resumed.", Name);
    }

    protected virtual ItemAdmissionStatus? AdmissionSnapshot() => null;

    public PollerStatus GetStatus() {
        var admission = AdmissionSnapshot();
        (int? heap, int? inflight) = GetItemCounts();
        bool paused;
        lock(_wakeLock) paused = _paused;

        lock(_statusLock) {
            return new PollerStatus(
                Name,
                _state,
                _isLeader,
                paused,
                _lastTickStartedAt,
                _lastTickSucceededAt,
                _nextWakeAt,
                _lastResultKind,
                Volatile.Read(ref _errors),
                _lastError,
                heap,
                inflight) { Admission = admission };
        }
    }

    internal (string Name, bool IsLeader, int? HeapCount, int? InflightCount) GetMetricsSnapshot() {
        bool isLeader;
        lock(_statusLock) isLeader = _isLeader;
        (int? heap, int? inflight) = GetItemCounts();
        return (Name, isLeader, heap, inflight);
    }

    /// <summary>Wakes the sleeping loop immediately without invoking <see cref="OnWake"/>.</summary>
    protected void Poke() {
        CancellationTokenSource? toCancel;
        lock(_wakeLock) {
            _immediate = true;
            toCancel = _sleepCts;
        }
        CancelCts(toCancel);
    }

    /// <summary>Marks WakeAt hints up to <paramref name="untilTicks"/> as consumed.</summary>
    protected void ClearWakeHintsUpTo(long untilTicks) {
        lock(_wakeLock) {
            if(_hintTicks <= untilTicks) _hintTicks = long.MaxValue;
        }
    }

    protected void ResetWakeHints() {
        lock(_wakeLock) {
            _immediate = false;
            _hintTicks = long.MaxValue;
        }
    }

    private static void CancelCts(CancellationTokenSource? cts) {
        if(cts is null) return;
        try { cts.Cancel(); } catch(ObjectDisposedException) { }
    }

    // ---- main loop ----

    public async Task RunAsync(CancellationToken stop, CancellationToken hostShutdownToken = default) {
        HostShutdownToken = hostShutdownToken;
        bool faulted = false;

        try {
            await OnStartAsync(stop).ConfigureAwait(false);

            if(Options.InitialDelay > TimeSpan.Zero)
                await SleepAsync(Options.InitialDelay, stop).ConfigureAwait(false);

            if(Options.LeaderKey is null) {
                SetLeader(true);
                await RunWithoutLeaderElectionAsync(stop).ConfigureAwait(false);
                return;
            }

            await RunWithLeaderElectionAsync(stop).ConfigureAwait(false);
        } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
            // Normal shutdown.
        } catch(Exception ex) {
            faulted = true;
            RecordError(ex, PollerState.Faulted);
            throw;
        } finally {
            SetLeader(false);
            if(!faulted) SetState(PollerState.Stopped, null);
            try { await OnStopAsync(hostShutdownToken).ConfigureAwait(false); } catch(Exception ex) { Logger.LogError(ex, "'{Poller}' failed while stopping.", Name); }
        }
    }

    private async Task RunWithoutLeaderElectionAsync(CancellationToken stop) {
        while(!stop.IsCancellationRequested) {
            try {
                await OnBecameLeaderAsync(stop).ConfigureAwait(false);
                Volatile.Write(ref _errors, 0);
                ClearLastError();
                break;
            } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
                return;
            } catch(Exception ex) {
                int count = Interlocked.Increment(ref _errors);
                TimeSpan delay = ErrorDelay();
                RecordError(ex, PollerState.Sleeping, Now + delay);
                Logger.LogError(ex, "'{Poller}' failed to initialize lifecycle ({Count} consecutive errors); retrying in {Delay}.",
                    Name, count, delay);
                await SleepAsync(delay, stop).ConfigureAwait(false);
            }
        }

        try {
            await RunPollLoopAsync(stop).ConfigureAwait(false);
        } finally {
            try {
                await OnLeadershipLostAsync().ConfigureAwait(false);
            } catch(Exception ex) {
                Logger.LogError(ex, "'{Poller}' failed in OnLeadershipLostAsync.", Name);
            }
        }
    }

    private async Task RunWithLeaderElectionAsync(CancellationToken stop) {
        while(!stop.IsCancellationRequested) {
            SetState(PollerState.WaitingLeadership, null);
            SetLeader(false);

            long acquisitionStartedAt = TimeProvider.GetTimestamp();
            ILeaderLease? lease;
            try {
                lease = await _elector
                    .TryAcquireAsync(Options.LeaderKey!, Options.LeaderTtl, stop)
                    .ConfigureAwait(false);
            } catch(OperationCanceledException) when(stop.IsCancellationRequested) {
                break;
            } catch(Exception ex) {
                int count = Interlocked.Increment(ref _errors);
                TimeSpan delay = ErrorDelay();
                RecordError(ex, PollerState.WaitingLeadership, Now + delay);
                Logger.LogError(ex, "'{Poller}' failed to acquire leadership ({Count} consecutive errors); retrying in {Delay}.",
                    Name, count, delay);
                await Task.Delay(delay, TimeProvider, stop).ConfigureAwait(false);
                continue;
            }

            if(lease is null) {
                Volatile.Write(ref _errors, 0);
                ClearLastError();
                SetState(PollerState.WaitingLeadership, Now + Options.FollowerRetry);
                await SleepFollowerAsync(stop).ConfigureAwait(false);
                continue;
            }

            Logger.LogInformation("'{Poller}' acquired leadership (key: {Key}).", Name, Options.LeaderKey);
            SetLeader(true);

            bool failed = false;
            try {
                try {
                    using CancellationTokenSource lostCts = lease.LockLostToken.CanBeCanceled
                        ? CancellationTokenSource.CreateLinkedTokenSource(lease.LockLostToken)
                        : new CancellationTokenSource();

                    using CancellationTokenSource leaderCts = CancellationTokenSource.CreateLinkedTokenSource(stop, lostCts.Token);
                    LeadershipToken = lostCts.Token;

                    using CancellationTokenSource renewCts = CancellationTokenSource.CreateLinkedTokenSource(lostCts.Token);
                    Task renewTask = RenewLoopAsync(lease, acquisitionStartedAt, lostCts, renewCts.Token);

                    try {
                        leaderCts.Token.ThrowIfCancellationRequested();
                        await OnBecameLeaderAsync(leaderCts.Token).ConfigureAwait(false);
                        Volatile.Write(ref _errors, 0);
                        ClearLastError();
                        await RunPollLoopAsync(leaderCts.Token).ConfigureAwait(false);
                    } catch(OperationCanceledException) when(leaderCts.IsCancellationRequested) {
                        // Leadership lost or shutdown requested.
                    } catch(Exception ex) {
                        failed = true;
                        int count = Interlocked.Increment(ref _errors);
                        RecordError(ex, PollerState.WaitingLeadership);
                        Logger.LogError(ex, "'{Poller}' failed in leader loop ({Count} consecutive errors).", Name, count);
                    } finally {
                        bool gracefulShutdown = !failed && stop.IsCancellationRequested && !lostCts.IsCancellationRequested;
                        if(lease.LockLostToken.IsCancellationRequested && !stop.IsCancellationRequested)
                            Logger.LogWarning("'{Poller}' leadership lock was lost via LockLostToken (key: {Key}).", Name, Options.LeaderKey);

                        if(!gracefulShutdown && !lostCts.IsCancellationRequested)
                            await lostCts.CancelAsync().ConfigureAwait(false);

                        try {
                            await OnReleasingLeadershipAsync(leadershipLost: !gracefulShutdown, HostShutdownToken).ConfigureAwait(false);
                        } catch(Exception ex) {
                            Logger.LogError(ex, "'{Poller}' failed while draining work before releasing leadership.", Name);
                        }

                        LeadershipToken = CancellationToken.None;
                        await leaderCts.CancelAsync().ConfigureAwait(false);
                        await renewCts.CancelAsync().ConfigureAwait(false);
                        try { await renewTask.ConfigureAwait(false); } catch(OperationCanceledException) { }
                    }
                } finally {
                    try {
                        await lease.DisposeAsync().ConfigureAwait(false);
                    } catch(Exception ex) {
                        // The backend still owns lease expiry. Do not keep working as leader
                        // or bypass acquisition just because release could not be confirmed.
                        failed = true;
                        Interlocked.Increment(ref _errors);
                        RecordError(ex, PollerState.WaitingLeadership);
                        Logger.LogWarning(ex, "'{Poller}' could not release leadership lease (key: {Key}).",
                            Name, Options.LeaderKey);
                    }
                }
            } finally {
                SetLeader(false);
                ResetWakeHints();
                try {
                    await OnLeadershipLostAsync().ConfigureAwait(false);
                } catch(Exception ex) {
                    Logger.LogError(ex, "'{Poller}' failed in OnLeadershipLostAsync.", Name);
                }
            }

            if(!stop.IsCancellationRequested) {
                if(failed) {
                    TimeSpan delay = ErrorDelay();
                    SetState(PollerState.WaitingLeadership, Now + delay);
                    await Task.Delay(delay, TimeProvider, stop).ConfigureAwait(false);
                } else {
                    await SleepFollowerAsync(stop).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task RunPollLoopAsync(CancellationToken ct) {
        while(!ct.IsCancellationRequested) {
            await WaitIfPausedAsync(ct).ConfigureAwait(false);

            // The tick about to start satisfies pending immediate wake requests.
            lock(_wakeLock) _immediate = false;
            ClearWakeHintsUpTo(Now.UtcTicks);

            TimeSpan delay;
            long startTimestamp = TimeProvider.GetTimestamp();
            using(Activity? activity = Metrics.StartTickActivity(Name)) {
                RecordTickStarted();

                try {
                    PollResult result = await TickAsync(ct).ConfigureAwait(false);
                    Volatile.Write(ref _errors, 0);
                    delay = DelayFor(result);

                    double elapsedMs = TimeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
                    string kindName = result.Kind.ToString();
                    Metrics.RecordTick(Name, kindName, elapsedMs);
                    activity?.SetTag("polling.result", kindName);
                    RecordTickSucceeded(result.Kind);
                } catch(OperationCanceledException) when(ct.IsCancellationRequested) {
                    break;
                } catch(Exception ex) {
                    int count = Interlocked.Increment(ref _errors);
                    delay = ErrorDelay();
                    double elapsedMs = TimeProvider.GetElapsedTime(startTimestamp).TotalMilliseconds;
                    Metrics.RecordTick(Name, "Error", elapsedMs);
                    activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                    RecordError(ex, PollerState.Sleeping, Now + delay);

                    Logger.LogError(ex, "'{Poller}' poll tick failed ({Count} consecutive errors); retrying in {Delay}.",
                        Name, count, delay);
                }
            }

            try {
                if(delay <= TimeSpan.Zero) await Task.Yield();
                else await SleepAsync(delay, ct).ConfigureAwait(false);
            } catch(OperationCanceledException) when(ct.IsCancellationRequested) {
                break;
            }
        }
    }

    private async Task RenewLoopAsync(ILeaderLease lease, long lastRenewed, CancellationTokenSource lostCts, CancellationToken ct) {
        long ttlTicks = Options.LeaderTtl.Ticks;
        long safeDeadlineTicks = Math.Max(1, (long)((Int128)ttlTicks * 4 / 5));
        long intervalTicks = Math.Clamp(ttlTicks / 3, 1, MaxCtsTimeout.Ticks);
        long minRetryTicks = Math.Min(TimeSpan.FromMilliseconds(50).Ticks, intervalTicks);
        bool lastAttemptFailed = false;

        long RemainingTicks() => safeDeadlineTicks - Math.Max(0, TimeProvider.GetElapsedTime(lastRenewed).Ticks);

        while(!ct.IsCancellationRequested) {
            long remainingTicks = RemainingTicks();
            if(remainingTicks <= 0) break;

            // Bound the retry by the remaining budget *after* calculating the retry floor.
            // Also round sub-millisecond waits up to avoid timer truncation and busy loops.
            long interval = lastAttemptFailed ? Math.Max(intervalTicks / 3, minRetryTicks) : intervalTicks;
            await Task.Delay(TimerDelay(Math.Min(interval, remainingTicks)), TimeProvider, ct).ConfigureAwait(false);

            long attemptStartedAt = TimeProvider.GetTimestamp();
            remainingTicks = RemainingTicks();
            if(remainingTicks <= 0) break;

            using CancellationTokenSource deadline = new(TimerDelay(remainingTicks), TimeProvider);
            using CancellationTokenSource attempt = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);

            Task<bool>? renew = null;
            try {
                // Passing a token is not enough: a provider may ignore it or stall. Bound the local
                // wait, then abandon the lease. A late completion can never restore local leadership.
                renew = lease.RenewAsync(attempt.Token).AsTask();
                bool ok = await renew.WaitAsync(attempt.Token).ConfigureAwait(false);
                if(ct.IsCancellationRequested) return;
                if(deadline.IsCancellationRequested || RemainingTicks() <= 0) break;
                if(ok) {
                    // Conservative timestamp: the backend could have renewed before the response.
                    lastRenewed = attemptStartedAt;
                    lastAttemptFailed = false;
                    continue;
                }

                Logger.LogWarning("'{Poller}' leadership lock was lost (key: {Key}).", Name, Options.LeaderKey);
                await lostCts.CancelAsync().ConfigureAwait(false);
                return;
            } catch(OperationCanceledException) when(attempt.IsCancellationRequested) {
                if(renew is not null) ObserveFault(renew);
                if(ct.IsCancellationRequested) return;
                break;
            } catch(Exception ex) {
                if(RemainingTicks() <= 0) break;
                lastAttemptFailed = true;
                Logger.LogWarning(ex, "'{Poller}' leadership renewal encountered a transient error; retrying before TTL expires.", Name);
            }
        }

        if(!ct.IsCancellationRequested) {
            Logger.LogError("'{Poller}' leadership renewal deadline exceeded; relinquishing leadership.", Name);
            await lostCts.CancelAsync().ConfigureAwait(false);
        }
    }

    private static TimeSpan TimerDelay(long ticks) =>
        TimeSpan.FromTicks(Math.Clamp(ticks, TimeSpan.TicksPerMillisecond, MaxCtsTimeout.Ticks));

    internal static void ObserveFault(Task task) =>
        _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private async Task WaitIfPausedAsync(CancellationToken ct) {
        while(true) {
            ct.ThrowIfCancellationRequested();

            CancellationTokenSource pauseCts;
            lock(_wakeLock) {
                if(!_paused) return;
                pauseCts = new CancellationTokenSource();
                _pauseCts = pauseCts;
            }

            SetState(PollerState.Paused, null);
            try {
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, pauseCts.Token);
                await Task.Delay(Timeout.InfiniteTimeSpan, TimeProvider, linked.Token).ConfigureAwait(false);
            } catch(OperationCanceledException) when(!ct.IsCancellationRequested) {
                // Resume() was called.
            } finally {
                lock(_wakeLock) {
                    if(ReferenceEquals(_pauseCts, pauseCts))
                        _pauseCts = null;
                }
                pauseCts.Dispose();
            }
        }
    }

    private Task SleepFollowerAsync(CancellationToken stop) {
        return Task.Delay(Jit(Options.FollowerRetry, TimeSpan.FromMilliseconds(50)), TimeProvider, stop);
    }

    private TimeSpan DelayFor(PollResult r) {
        switch(r.Kind) {
            case PollKind.Busy:
                ResetIdleBackoff();
                return TimeSpan.Zero;

            case PollKind.Active:
                ResetIdleBackoff();
                return ResolveActiveDelay();

            case PollKind.Idle:
                return ResolveIdleDelay();

            case PollKind.At: {
                ResetIdleBackoff();
                TimeSpan d = r.At - Now;
                if(d < TimeSpan.Zero) d = TimeSpan.Zero;
                return ClampAtDelay(d);
            }

            default:
                return ResolveActiveDelay();
        }
    }

    private TimeSpan ErrorDelay() {
        int errors = Math.Max(1, Volatile.Read(ref _errors));
        int shift = Math.Min(errors - 1, 6);
        long ticks = Options.ErrorBackoff.Ticks;
        long cap = Math.Max(Options.MaxErrorBackoff.Ticks, ticks);

        for(int i = 0; i < shift; i++) {
            if(ticks > cap / 2) {
                ticks = cap;
                break;
            }
            ticks *= 2;
        }

        return Jit(TimeSpan.FromTicks(ticks), TimeSpan.FromMilliseconds(1));
    }

    protected TimeSpan Jit(TimeSpan d, TimeSpan minDelay = default) {
        if(d <= TimeSpan.Zero) return TimeSpan.Zero;
        double j = Math.Clamp(Options.Jitter, 0d, 1d);
        if(j == 0d) return d;

        TimeSpan jittered = d.WithJitter(Percentage.FromDouble(j));
        return minDelay > TimeSpan.Zero && d >= minDelay && jittered < minDelay ? minDelay : jittered;
    }

    /// <summary>Sleeps for <paramref name="delay"/> unless woken early by Wake, WakeAt, or Pause.</summary>
    private async Task SleepAsync(TimeSpan delay, CancellationToken ct) {
        DateTimeOffset deadline = Now + delay;

        while(true) {
            ct.ThrowIfCancellationRequested();

            TimeSpan remaining;
            CancellationTokenSource sleepCts;
            DateTimeOffset targetAt;

            lock(_wakeLock) {
                if(_paused) return;

                long nowTicks = Now.UtcTicks;
                if(_immediate) {
                    _immediate = false;
                    if(_hintTicks <= nowTicks) _hintTicks = long.MaxValue;
                    return;
                }

                long targetTicks = deadline.UtcTicks;
                bool hintIsTarget = false;
                if(_hintTicks <= targetTicks) {
                    targetTicks = _hintTicks;
                    hintIsTarget = true;
                }

                long diffTicks = targetTicks - nowTicks;
                if(diffTicks <= 0) {
                    if(hintIsTarget) _hintTicks = long.MaxValue;
                    return;
                }

                targetAt = new DateTimeOffset(targetTicks, TimeSpan.Zero);
                remaining = TimeSpan.FromTicks(diffTicks);
                if(remaining > TimeSpan.FromHours(1)) remaining = TimeSpan.FromHours(1);

                sleepCts = new CancellationTokenSource();
                _sleepCts = sleepCts;
            }

            SetState(PollerState.Sleeping, targetAt);
            try {
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(ct, sleepCts.Token);
                await Task.Delay(remaining, TimeProvider, linked.Token).ConfigureAwait(false);
            } catch(OperationCanceledException) when(!ct.IsCancellationRequested) {
                // Woken by Wake / WakeAt / Pause.
            } finally {
                lock(_wakeLock) {
                    if(ReferenceEquals(_sleepCts, sleepCts))
                        _sleepCts = null;
                }
                sleepCts.Dispose();
            }
        }
    }

    // ---- status helpers ----

    private void SetLeader(bool isLeader) {
        lock(_statusLock) _isLeader = isLeader;
    }

    private void SetState(PollerState state, DateTimeOffset? nextWakeAt) {
        lock(_statusLock) {
            _state = state;
            _nextWakeAt = nextWakeAt;
        }
    }

    private void ClearLastError() {
        lock(_statusLock) _lastError = null;
    }

    private void RecordTickStarted() {
        lock(_statusLock) {
            _state = PollerState.Running;
            _lastTickStartedAt = Now;
            _nextWakeAt = null;
        }
    }

    private void RecordTickSucceeded(PollKind kind) {
        lock(_statusLock) {
            _lastTickSucceededAt = Now;
            _lastResultKind = kind;
            _lastError = null;
        }
    }

    private void RecordError(Exception ex, PollerState state = PollerState.Running, DateTimeOffset? nextWakeAt = null) {
        lock(_statusLock) {
            _state = state;
            _nextWakeAt = nextWakeAt;
            _lastError = ex.Message;
        }
    }
}
