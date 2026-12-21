using System.Collections.Concurrent;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// Bounded background sweep of idle sliding-window log identities.
/// </summary>
/// <remarks>
/// The timer holds this maintenance object, which owns the limiter. That ownership ends when
/// <see cref="Dispose"/> stops the timer, so no weak reference is needed to break the cycle.
/// A tick retires at most 256 entries and skips itself when a previous tick still holds the gate.
/// </remarks>
internal sealed class SweepMaintenance(SlidingWindowLogRateLimiter owner) : IDisposable {
    private const int EntriesPerTick = 256;
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private IEnumerator<KeyValuePair<string, KeyLog>>? _cursor;

    /// <summary>Starts the timer without capturing an ambient execution context.</summary>
    /// <param name="timeProvider">Clock that creates the timer.</param>
    /// <param name="interval">Tick interval.</param>
    public void Start(TimeProvider timeProvider, TimeSpan interval) {
        // The timer captures the ambient ExecutionContext. Policies resolve lazily during a
        // request, so suppress flow while creating it to avoid retaining request-scoped
        // AsyncLocals such as HttpContext for the limiter's lifetime.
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
        if(!this._gate.TryEnter()) {
            return;
        }

        int pruned = 0;
        try {
            MonotonicTimestamp windowStart = owner.TimeProvider.GetMonotonicTimestamp() - owner.Window;
            this._cursor ??= owner.State.GetEnumerator();
            for(int count = 0; count < EntriesPerTick; count++) {
                if(!this._cursor.MoveNext()) {
                    this.DisposeCursor();
                    break;
                }

                KeyValuePair<string, KeyLog> entry = this._cursor.Current;
                if(entry.Value.TryRetire(windowStart, owner.State, entry)) pruned++;
            }
        } finally {
            this._gate.Exit();
        }

        if(pruned != 0 && owner.KeyCapacity is { } capacity) {
            try {
                RateLimitingMetrics.RecordPartitions(capacity.PolicyName, pruned, saturated: false);
            }
            catch(Exception error) when(error is not OutOfMemoryException) {
                // A synchronous telemetry subscriber cannot fail the background timer.
            }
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

    /// <summary>Stops and releases the timer and the sweep cursor.</summary>
    public void Dispose() {
        lock(this._gate) {
            this._timer?.Dispose();
            this._timer = null;
            this.DisposeCursor();
        }
    }
}
