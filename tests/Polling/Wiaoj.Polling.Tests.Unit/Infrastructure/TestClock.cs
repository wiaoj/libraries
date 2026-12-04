using Microsoft.Extensions.Time.Testing;

namespace Wiaoj.Polling.Tests.Unit.Infrastructure;

internal sealed class TestClock() : FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)) {
    private readonly Lock _waitLock = new();
    private TaskCompletionSource _timerRegistered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<TimeSpan, long> _timerCountsByDueTime = [];
    private long _timerCreatedCount;
    private long _wallClockOffsetTicks;

    public void JumpUtc(TimeSpan delta) => Interlocked.Add(ref _wallClockOffsetTicks, delta.Ticks);

    public override DateTimeOffset GetUtcNow() => base.GetUtcNow().AddTicks(Volatile.Read(ref _wallClockOffsetTicks));
    public override long GetTimestamp() => base.GetUtcNow().UtcTicks;

    public long TimerCreatedCount => Volatile.Read(ref _timerCreatedCount);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        TaskCompletionSource registered;
        lock(_waitLock) {
            _timerCountsByDueTime.TryGetValue(dueTime, out long count);
            _timerCountsByDueTime[dueTime] = count + 1;
            Interlocked.Increment(ref _timerCreatedCount);
            registered = _timerRegistered;
            _timerRegistered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        registered.TrySetResult();

        return timer;
    }

    public long TimerCount(TimeSpan dueTime) {
        lock(_waitLock) return _timerCountsByDueTime.GetValueOrDefault(dueTime);
    }

    public Task WaitForNewTimerAsync(long previousCount, CancellationToken ct = default) =>
        WaitForTimerRegistrationAsync(() => _timerCreatedCount > previousCount, ct);

    public Task WaitForNewTimerAsync(TimeSpan dueTime, long previousCount, CancellationToken ct) =>
        WaitForTimerRegistrationAsync(() => _timerCountsByDueTime.GetValueOrDefault(dueTime) > previousCount, ct);

    private async Task WaitForTimerRegistrationAsync(Func<bool> condition, CancellationToken ct) {
        while(true) {
            Task registered;
            lock(_waitLock) {
                if(condition()) return;
                registered = _timerRegistered.Task;
            }

            await registered.WaitAsync(TimeSpan.FromSeconds(5), ct);
        }
    }
}
