using System.Threading.Channels;

namespace Wiaoj.LoadBalancing.Tests.Chaos.Helpers;

/// <summary>Manually releases readiness-round delays in a test; all other timers remain real.</summary>
/// <remarks>Use a dedicated instance for one monitor. The round interval must differ from the probe timeout.</remarks>
internal sealed class ReadinessRoundClock : TimeProvider {
    private readonly Channel<ScheduledRound> _rounds = Channel.CreateUnbounded<ScheduledRound>();
    private readonly TimeSpan _interval;
    private long _ticks;

    /// <summary>Creates a clock that intercepts one-shot timers scheduled for the supplied interval.</summary>
    public ReadinessRoundClock(TimeSpan interval) {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        _interval = interval;
    }

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

    /// <summary>Waits until the monitor schedules its next delay, after publishing the previous round.</summary>
    public ValueTask<ScheduledRound> WaitForRoundAsync(CancellationToken cancellationToken) =>
        _rounds.Reader.ReadAsync(cancellationToken);

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        ArgumentNullException.ThrowIfNull(callback);
        if(dueTime != _interval || period != Timeout.InfiniteTimeSpan)
            return TimeProvider.System.CreateTimer(callback, state, dueTime, period);

        var timer = new ScheduledRound(this, callback, state);
        if(!_rounds.Writer.TryWrite(timer))
            throw new InvalidOperationException("The readiness round could not be scheduled.");
        return timer;
    }

    /// <summary>A pending one-shot readiness delay owned by its clock.</summary>
    public sealed class ScheduledRound : ITimer {
        private readonly ReadinessRoundClock _clock;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private int _firedOrDisposed;

        internal ScheduledRound(ReadinessRoundClock clock, TimerCallback callback, object? state) {
            _clock = clock;
            _callback = callback;
            _state = state;
        }

        /// <summary>Advances the virtual clock by one interval and releases the delay, at most once.</summary>
        public void Advance() {
            if(Interlocked.Exchange(ref _firedOrDisposed, 1) != 0)
                return;
            Interlocked.Add(ref _clock._ticks, _clock._interval.Ticks);
            _callback(_state);
        }

        bool ITimer.Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        void IDisposable.Dispose() => Interlocked.Exchange(ref _firedOrDisposed, 1);

        ValueTask IAsyncDisposable.DisposeAsync() {
            ((IDisposable)this).Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
