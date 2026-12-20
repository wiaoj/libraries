namespace Wiaoj.Resilience.Tests.Unit.Helpers;

// Observes the three things a paused/cancelled operation commonly leaks: a timer that
// was never disposed, background work that never finished, and a resource that was
// never disposed. It only sees what the test routes through it; a detached task that
// no one holds is out of reach.
internal static class LeakAssertions {
    public static void AssertNoPendingTimers(TrackingTimeProvider timeProvider) {
        Assert.Equal(0, timeProvider.PendingTimers);
    }

    public static void AssertCompleted(params Task[] backgroundWork) {
        Assert.All(backgroundWork, task => Assert.True(task.IsCompleted, $"Background work '{task.Id}' is still pending."));
    }

    public static void AssertCompleted(Exception? originalFailure, params Task[] backgroundWork) {
        try {
            AssertCompleted(backgroundWork);
        } catch(Exception cleanupFailure) when(originalFailure is not null) {
            originalFailure.Data[CleanupFailureDataKey] = cleanupFailure;
        }
    }

    public static void AssertDisposed(params DisposalProbe[] resources) {
        Assert.All(resources, resource => Assert.True(resource.IsDisposed, "A tracked resource was not disposed."));
    }

    internal const string CleanupFailureDataKey = nameof(LeakAssertions) + ".CleanupFailure";
}

// Forwards to a real clock while remembering every timer it created, so a test can
// assert that cleanup disposed them. Advance the inner FakeTimeProvider directly.
internal sealed class TrackingTimeProvider(TimeProvider inner) : TimeProvider {
    private readonly Lock _gate = new();
    private readonly List<TrackingTimer> _timers = [];

    public int PendingTimers {
        get { lock(this._gate) { return this._timers.Count(static timer => !timer.IsDisposed); } }
    }

    public override long TimestampFrequency => inner.TimestampFrequency;
    public override long GetTimestamp() => inner.GetTimestamp();
    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();
    public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) {
        TrackingTimer timer = new(inner.CreateTimer(callback, state, dueTime, period));
        lock(this._gate) { this._timers.Add(timer); }
        return timer;
    }
}

internal sealed class TrackingTimer(ITimer inner) : ITimer {
    public bool IsDisposed { get; private set; }

    public bool Change(TimeSpan dueTime, TimeSpan period) => inner.Change(dueTime, period);

    public void Dispose() {
        this.IsDisposed = true;
        inner.Dispose();
    }

    public ValueTask DisposeAsync() {
        this.IsDisposed = true;
        return inner.DisposeAsync();
    }
}

// A wrapper the test hands to the code under test; disposal of the wrapper is the
// observable fact. It intentionally does not claim anything about the inner object's
// own finalizer or about references kept elsewhere.
internal sealed class DisposalProbe : IDisposable, IAsyncDisposable {
    private readonly IDisposable? _inner;
    private readonly IAsyncDisposable? _asyncInner;

    private DisposalProbe(IDisposable? inner, IAsyncDisposable? asyncInner) {
        this._inner = inner;
        this._asyncInner = asyncInner;
    }

    public bool IsDisposed { get; private set; }

    public static DisposalProbe Wrap(IDisposable inner) => new(inner, null);

    public static DisposalProbe Wrap(IAsyncDisposable inner) => new(null, inner);

    public void Dispose() {
        this.IsDisposed = true;
        this._inner?.Dispose();
    }

    public async ValueTask DisposeAsync() {
        this.IsDisposed = true;
        if(this._asyncInner is not null) {
            await this._asyncInner.DisposeAsync();
        }

        this._inner?.Dispose();
    }
}
