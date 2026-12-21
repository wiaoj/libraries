using System.Collections.Concurrent;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// Bounded background sweep of idle sliding-window log identities.
/// </summary>
/// <remarks>
/// Holds a weak reference to the limiter so a timer that outlives a dropped wrapper does not root it.
/// A tick retires at most 256 entries and skips itself when a previous tick still holds the gate.
/// </remarks>
internal sealed class SweepMaintenance(SlidingWindowLogRateLimiter owner) {
    private const int EntriesPerTick = 256;
    private readonly WeakReference<SlidingWindowLogRateLimiter> _owner = new(owner);
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private IEnumerator<KeyValuePair<string, KeyLog>>? _cursor;

    /// <summary>Starts the timer without capturing an ambient execution context.</summary>
    /// <param name="timeProvider">Clock that creates the timer.</param>
    /// <param name="interval">Tick interval.</param>
    public void Start(TimeProvider timeProvider, TimeSpan interval) {
        // A composed limiter has no disposal contract. Neither the timer nor a captured
        // ambient execution context should root the limiter after its wrapper is dropped.
        if(ExecutionContext.IsFlowSuppressed()) {
            this.StartTimer(timeProvider, interval);
        }
        else {
            using(ExecutionContext.SuppressFlow()) {
                this.StartTimer(timeProvider, interval);
            }
        }
    }

    private void StartTimer(TimeProvider timeProvider, TimeSpan interval) {
        this._timer = timeProvider.CreateTimer(static state => ((SweepMaintenance)state!).Tick(),
            this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        this._timer.Change(interval, interval);
    }

    private void Tick() {
        if(!this._owner.TryGetTarget(out SlidingWindowLogRateLimiter? limiter)) {
            Interlocked.Exchange(ref this._timer, null)?.Dispose();
            this.ClearCursor();
            return;
        }

        if(!this._gate.TryEnter()) {
            return;
        }

        int pruned = 0;
        try {
            MonotonicTimestamp windowStart = limiter._timeProvider.GetMonotonicTimestamp() - limiter._window;
            this._cursor ??= limiter._state.GetEnumerator();
            for(int count = 0; count < EntriesPerTick; count++) {
                if(!this._cursor.MoveNext()) {
                    this.DisposeCursor();
                    break;
                }

                KeyValuePair<string, KeyLog> entry = this._cursor.Current;
                if(entry.Value.TryRetire(windowStart, limiter._state, entry)) pruned++;
            }
        } finally {
            this._gate.Exit();
        }

        if(pruned != 0 && limiter._keyCapacity is { } capacity) {
            try {
                RateLimitingMetrics.RecordPartitions(capacity.PolicyName, pruned, saturated: false);
            }
            catch(Exception error) when(error is not OutOfMemoryException) {
                // A synchronous telemetry subscriber cannot fail the background timer.
            }
        }
    }

    private void ClearCursor() {
        lock(this._gate) {
            this.DisposeCursor();
        }
    }

    private void DisposeCursor() {
        this._cursor?.Dispose();
        this._cursor = null;
    }

    /// <summary>Clears retained state and the in-progress sweep cursor.</summary>
    /// <param name="state">Dictionary owned by the limiter.</param>
    public void Reset(ConcurrentDictionary<string, KeyLog> state) {
        lock(this._gate) {
            state.Clear();
            this.DisposeCursor();
        }
    }
}
