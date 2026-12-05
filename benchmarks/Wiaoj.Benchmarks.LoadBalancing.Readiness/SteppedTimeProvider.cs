internal sealed class SteppedTimeProvider : TimeProvider {
    private readonly object _gate = new();
    private readonly List<ScheduledTimer> _scheduled = [];
    private long _now;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _now);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        if(period != global::System.Threading.Timeout.InfiniteTimeSpan || dueTime <= TimeSpan.Zero)
            throw new InvalidOperationException("The fixture expects a positive one-shot readiness timer.");
        lock(_gate) {
            var timer = new ScheduledTimer(callback, state, GetTimestamp() + dueTime.Ticks);
            _scheduled.Add(timer);
            return timer;
        }
    }

    public void Advance(TimeSpan elapsed) {
        ScheduledTimer[] due;
        lock(_gate) {
            long now = Interlocked.Add(ref _now, elapsed.Ticks);
            due = _scheduled.Where(timer => timer.At <= now).OrderBy(timer => timer.At).ToArray();
            _scheduled.RemoveAll(timer => timer.At <= now);
        }
        foreach(var timer in due)
            timer.Fire();
    }

    private sealed class ScheduledTimer(TimerCallback callback, object? state, long at) : ITimer {
        private int _completed;
        public long At { get; } = at;
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
        public void Dispose() => Interlocked.Exchange(ref _completed, 1);
        public ValueTask DisposeAsync() {
            Dispose();
            return ValueTask.CompletedTask;
        }
        public void Fire() {
            if(Interlocked.Exchange(ref _completed, 1) == 0)
                callback(state);
        }
    }
}
