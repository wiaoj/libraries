using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Polling.Tests.Unit.Infrastructure;

internal sealed class TestClock() : FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)) {
    private readonly Lock _waitLock = new();
    private readonly List<TaskCompletionSource> _waiters = [];
    private readonly Dictionary<TimeSpan, long> _timerCountsByDueTime = [];
    private long _timerCreatedCount;
    private long _wallClockOffsetTicks;

    public void JumpUtc(TimeSpan delta) => Interlocked.Add(ref _wallClockOffsetTicks, delta.Ticks);

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(Volatile.Read(ref _wallClockOffsetTicks));
    public override long GetTimestamp() => base.GetUtcNow().UtcTicks;

    public long TimerCreatedCount => Volatile.Read(ref _timerCreatedCount);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        Interlocked.Increment(ref _timerCreatedCount);

        lock(_waitLock) {
            _timerCountsByDueTime.TryGetValue(dueTime, out long count);
            _timerCountsByDueTime[dueTime] = count + 1;
            foreach(TaskCompletionSource tcs in _waiters)
                tcs.TrySetResult();
            _waiters.Clear();
        }

        return timer;
    }

    public long TimerCount(TimeSpan dueTime) {
        lock(_waitLock) return _timerCountsByDueTime.GetValueOrDefault(dueTime);
    }

    public async Task WaitForNewTimerAsync(long previousCount, CancellationToken ct = default) {
        while(Volatile.Read(ref _timerCreatedCount) <= previousCount) {
            TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            lock(_waitLock) {
                if(Volatile.Read(ref _timerCreatedCount) > previousCount)
                    return;
                _waiters.Add(tcs);
            }
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
    }
}
