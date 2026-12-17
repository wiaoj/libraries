using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// An exact sliding-window log <see cref="IRateLimitAlgorithm"/> that tracks individual request timestamps.
/// Idle logs are removed in bounded batches as their last timestamps expire.
/// </summary>
public sealed class SlidingWindowLogRateLimiter : IRateLimitAlgorithm {
    private const string AlgorithmName = "SlidingWindowLog";
    private readonly int _limit;
    private readonly TimeSpan _window;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SlidingWindowLogRateLimiter> _logger;
    private readonly ConcurrentDictionary<string, KeyLog> _state = new(StringComparer.Ordinal);
    private readonly SweepMaintenance _maintenance;

    private static readonly TimeSpan MinimumSweepInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaximumSweepInterval = TimeSpan.FromSeconds(30);

    internal int TrackedKeyCount => this._state.Count;

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingWindowLogRateLimiter"/> class.
    /// </summary>
    /// <param name="limit">The maximum total cost allowed within any rolling lookback window.</param>
    /// <param name="window">The rolling lookback window duration.</param>
    public SlidingWindowLogRateLimiter(
        int limit,
        TimeSpan window)
        : this(limit, window, TimeProvider.System, NullLogger<SlidingWindowLogRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingWindowLogRateLimiter"/> class with a custom time provider.
    /// </summary>
    /// <param name="limit">The maximum total cost allowed within any rolling lookback window.</param>
    /// <param name="window">The rolling lookback window duration.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    public SlidingWindowLogRateLimiter(
        int limit,
        TimeSpan window,
        TimeProvider timeProvider)
        : this(limit, window, timeProvider, NullLogger<SlidingWindowLogRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingWindowLogRateLimiter"/> class with a custom time provider and diagnostic logging.
    /// </summary>
    /// <param name="limit">The maximum total cost allowed within any rolling lookback window.</param>
    /// <param name="window">The rolling lookback window duration.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    public SlidingWindowLogRateLimiter(
        int limit,
        TimeSpan window,
        TimeProvider timeProvider,
        ILogger<SlidingWindowLogRateLimiter> logger) {
        Preca.ThrowIfNegativeOrZero(limit);
        Preca.ThrowIfNegativeOrZero(window);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._limit = limit;
        this._window = window;
        this._timeProvider = timeProvider;
        this._logger = logger;
        this._maintenance = new SweepMaintenance(this);
        this._maintenance.Start(timeProvider,
            TimeSpan.FromTicks(Math.Clamp(window.Ticks / 4, MinimumSweepInterval.Ticks, MaximumSweepInterval.Ticks)));
    }

    /// <inheritdoc/>
    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);
        cancellationToken.ThrowIfCancellationRequested();

        if(cost > this._limit) {
            RateLimitDecision oversized = RateLimitDecision.DeniedFor(RateLimitRejectionReason.CostExceedsCapacity);
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, oversized);
            return ValueTask.FromResult(oversized);
        }

        MonotonicTimestamp now;
        (bool allowed, long totalCost, MonotonicTimestamp? oldestExisting) result;
        while(true) {
            cancellationToken.ThrowIfCancellationRequested();
            KeyLog log = this._state.GetOrAdd(key, static _ => new KeyLog());
            now = this._timeProvider.GetMonotonicTimestamp();
            if(log.TryAdd(now, now - this._window, cost, this._limit, out result)) {
                break;
            }
        }

        (bool allowed, long totalCost, MonotonicTimestamp? oldestExisting) = result;

        if(!allowed) {
            TimeSpan retryAfter = oldestExisting is { } oldest ? (oldest + this._window) - now : this._window;
            if(retryAfter < TimeSpan.Zero) {
                retryAfter = TimeSpan.Zero;
            }

            RateLimitDecision deniedDecision = RateLimitDecision.DeniedFor(RateLimitRejectionReason.QuotaExceeded, retryAfter, remaining: 0);
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, deniedDecision);
            return ValueTask.FromResult(deniedDecision);
        }

        long remaining = Math.Max(0, this._limit - totalCost);
        RateLimitDecision allowedDecision = RateLimitDecision.Allowed(remaining);
        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, allowedDecision);
        return ValueTask.FromResult(allowedDecision);
    }

    /// <summary>
    /// Clears all tracked in-memory timestamp log state.
    /// </summary>
    public void Reset() {
        this._maintenance.Reset(this._state);
    }

    private sealed class SweepMaintenance(SlidingWindowLogRateLimiter owner) {
        private const int EntriesPerTick = 256;
        private readonly WeakReference<SlidingWindowLogRateLimiter> _owner = new(owner);
        private readonly object _gate = new();
        private ITimer? _timer;
        private IEnumerator<KeyValuePair<string, KeyLog>>? _cursor;

        public void Start(TimeProvider timeProvider, TimeSpan interval) {
            // A composed limiter has no disposal contract. Neither the timer nor a captured
            // ambient execution context should root the limiter after its wrapper is dropped.
            if(ExecutionContext.IsFlowSuppressed()) {
                this.StartTimer(timeProvider, interval);
            } else {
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

            if(!Monitor.TryEnter(this._gate)) {
                return;
            }

            try {
                MonotonicTimestamp windowStart = limiter._timeProvider.GetMonotonicTimestamp() - limiter._window;
                this._cursor ??= limiter._state.GetEnumerator();
                for(int count = 0; count < EntriesPerTick; count++) {
                    if(!this._cursor.MoveNext()) {
                        this.DisposeCursor();
                        break;
                    }

                    KeyValuePair<string, KeyLog> entry = this._cursor.Current;
                    entry.Value.TryRetire(windowStart, limiter._state, entry);
                }
            } finally {
                Monitor.Exit(this._gate);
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

        public void Reset(ConcurrentDictionary<string, KeyLog> state) {
            lock(this._gate) {
                state.Clear();
                this.DisposeCursor();
            }
        }
    }

    private readonly record struct LogEntry(MonotonicTimestamp Timestamp, int Cost);

    private sealed class KeyLog {
        private readonly List<LogEntry> _entries = [];
        private readonly object _gate = new();
        private bool _retired;

        public bool TryAdd(MonotonicTimestamp now, MonotonicTimestamp windowStart, int cost, int limit,
            out (bool Allowed, long TotalCost, MonotonicTimestamp? OldestExisting) result) {
            lock(this._gate) {
                if(this._retired) {
                    result = default;
                    return false;
                }

                this._entries.RemoveAll(entry => entry.Timestamp < windowStart);

                MonotonicTimestamp? oldestExisting = null;
                long existingCost = 0;
                foreach(LogEntry entry in this._entries) {
                    existingCost += entry.Cost;
                    if(oldestExisting is null || entry.Timestamp < oldestExisting) {
                        oldestExisting = entry.Timestamp;
                    }
                }

                long total = existingCost + cost;
                if(total > limit) {
                    result = (false, total, oldestExisting);
                    return true;
                }

                this._entries.Add(new LogEntry(now, cost));
                result = (true, total, oldestExisting);
                return true;
            }
        }

        public void TryRetire(MonotonicTimestamp windowStart, ConcurrentDictionary<string, KeyLog> state,
            KeyValuePair<string, KeyLog> ownEntry) {
            lock(this._gate) {
                foreach(LogEntry entry in this._entries) {
                    // Exactly on the boundary still counts, as it does on admission.
                    if(!(entry.Timestamp < windowStart)) {
                        return;
                    }
                }

                // The dictionary cannot remove a replacement holder, and this holder cannot
                // admit after removal: an admission must first acquire this same gate.
                if(state.TryRemove(ownEntry)) {
                    this._retired = true;
                }
            }
        }
    }
}