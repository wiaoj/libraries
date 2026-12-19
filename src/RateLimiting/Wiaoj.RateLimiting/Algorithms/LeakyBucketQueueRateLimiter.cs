using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Wiaoj.Extensions;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;
using Wiaoj.RateLimiting.Internal;

namespace Wiaoj.RateLimiting;

/// <summary>
/// A leaky-bucket-as-queue traffic shaping <see cref="IRateLimitAlgorithm"/> that smooths bursts by delaying admitted requests.
/// Utilizes <see cref="MonotonicTimestamp"/> to guarantee immune operation against system wall-clock skew and NTP corrections.
/// </summary>
/// <remarks>Cancellation before a slot starts refunds it only while it is the latest reservation. Other reservations keep their scheduled times.</remarks>
public sealed class LeakyBucketQueueRateLimiter : IRateLimitAlgorithm {
    private const string AlgorithmName = "LeakyBucketQueue";
    private readonly int _capacity;
    private readonly long _emissionIntervalTicks;
    private readonly long _maxBacklogTicks;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LeakyBucketQueueRateLimiter> _logger;
    private readonly ConcurrentDictionary<string, QueueState> _state = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="LeakyBucketQueueRateLimiter"/> class.
    /// </summary>
    /// <param name="capacity">The maximum queue backlog capacity before requests are rejected.</param>
    /// <param name="period">The duration required for a full backlog to drain to empty.</param>
    public LeakyBucketQueueRateLimiter(
        int capacity,
        TimeSpan period)
        : this(capacity, period, TimeProvider.System, NullLogger<LeakyBucketQueueRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="LeakyBucketQueueRateLimiter"/> class with a custom time provider.
    /// </summary>
    /// <param name="capacity">The maximum queue backlog capacity before requests are rejected.</param>
    /// <param name="period">The duration required for a full backlog to drain to empty.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    public LeakyBucketQueueRateLimiter(
        int capacity,
        TimeSpan period,
        TimeProvider timeProvider)
        : this(capacity, period, timeProvider, NullLogger<LeakyBucketQueueRateLimiter>.Instance) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="LeakyBucketQueueRateLimiter"/> class with a custom time provider and diagnostic logging.
    /// </summary>
    /// <param name="capacity">The maximum queue backlog capacity before requests are rejected.</param>
    /// <param name="period">The duration required for a full backlog to drain to empty.</param>
    /// <param name="timeProvider">The time provider instance.</param>
    /// <param name="logger">The logger instance.</param>
    public LeakyBucketQueueRateLimiter(
        int capacity,
        TimeSpan period,
        TimeProvider timeProvider,
        ILogger<LeakyBucketQueueRateLimiter> logger) {
        Preca.ThrowIfNegativeOrZero(capacity);
        Preca.ThrowIfNegativeOrZero(period);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._capacity = capacity;
        this._emissionIntervalTicks = period.Ticks / capacity;
        this._maxBacklogTicks = this._emissionIntervalTicks * capacity;
        this._timeProvider = timeProvider;
        this._logger = logger;
    }

    /// <inheritdoc/>
    public ValueTask<RateLimitDecision> TryAcquireAsync(
        string key,
        int cost,
        CancellationToken cancellationToken = default) {
        Preca.ThrowIfNullOrEmpty(key);
        Preca.ThrowIfNegativeOrZero(cost);

        cancellationToken.ThrowIfCancellationRequested();

        if(cost > this._capacity) {
            RateLimitDecision denied = RateLimitDecision.Denied(
                RateLimitRejectionReason.CostExceedsCapacity, remaining: this.ReadRemaining(key));
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, denied);
            return ValueTask.FromResult(denied);
        }

        TimeSpan increment = TimeSpan.FromTicks(this._emissionIntervalTicks * cost);
        while(!cancellationToken.IsCancellationRequested) {
            if(!this._state.TryGetValue(key, out QueueState? queue)) {
                MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
                if(cancellationToken.IsCancellationRequested) {
                    break;
                }
                MonotonicTimestamp tat = now + increment;
                if(!this._state.TryAdd(key, new QueueState(tat))) {
                    continue;
                }

                RateLimitDecision first = RateLimitDecision.Allowed(this.ComputeRemaining(tat, now));
                RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, first);
                return ValueTask.FromResult(first);
            }

            Reservation? reservation = null;
            RateLimitDecision decision = default;
            lock(queue.Gate) {
                if(cancellationToken.IsCancellationRequested) {
                    break;
                }

                MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
                if(cancellationToken.IsCancellationRequested) {
                    break;
                }
                MonotonicTimestamp start = now > queue.Tat ? now : queue.Tat;
                MonotonicTimestamp end = start + increment;
                TimeSpan backlog = end - now;

                if(backlog.Ticks > this._maxBacklogTicks) {
                    MonotonicTimestamp allowAt = end - TimeSpan.FromTicks(this._maxBacklogTicks);
                    decision = RateLimitDecision.Denied(
                        RateLimitRejectionReason.QuotaExceeded,
                        TimeSpan.Max(allowAt - now, TimeSpan.Zero),
                        remaining: 0);
                }
                else {
                    queue.Tat = end;
                    TimeSpan wait = start - now;
                    if(wait == TimeSpan.Zero) {
                        queue.RefundableTail = null;
                        decision = RateLimitDecision.Allowed(this.ComputeRemaining(end, now));
                    }
                    else {
                        reservation = new Reservation(queue, start, wait);
                        queue.RefundableTail = reservation;
                    }
                }
            }

            if(reservation is not null) {
                RateLimitingDiagnostics.RecordQueueSuspended(this._logger, AlgorithmName, key, cost, reservation.Wait);
                return new ValueTask<RateLimitDecision>(this.WaitForTurnAsync(key, cost, reservation, cancellationToken));
            }

            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, decision);
            return ValueTask.FromResult(decision);
        }

        return ValueTask.FromResult(RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled));
    }

    private async Task<RateLimitDecision> WaitForTurnAsync(
        string key,
        int cost,
        Reservation reservation,
        CancellationToken cancellationToken) {
        long startTimestamp = this._timeProvider.GetTimestamp();
        try {
            await this._timeProvider.Delay(reservation.Wait, cancellationToken).ConfigureAwait(false);
        }
        catch(OperationCanceledException) {
            this.SettleReservation(reservation, canceled: true);
            RateLimitingDiagnostics.RecordQueueCancelled(this._logger, AlgorithmName, key, cost);
            throw;
        }

        TimeSpan actualElapsed = this._timeProvider.GetElapsedTime(startTimestamp);
        long remaining = this.SettleReservation(reservation, canceled: false);
        RateLimitingDiagnostics.RecordQueueReleased(this._logger, AlgorithmName, key, actualElapsed);

        RateLimitDecision decision = RateLimitDecision.Allowed(remaining);
        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, key, cost, decision);
        return decision;
    }

    private long SettleReservation(Reservation reservation, bool canceled) {
        QueueState queue = reservation.Owner;
        lock(queue.Gate) {
            MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
            if(ReferenceEquals(queue.RefundableTail, reservation)) {
                queue.RefundableTail = null;
                // A predecessor must not move a successor's already promised slot.
                if(canceled && now < reservation.StartsAt) {
                    queue.Tat = reservation.StartsAt;
                }
            }

            return this.ComputeRemaining(queue.Tat, now);
        }
    }

    private long ReadRemaining(string key) {
        if(!this._state.TryGetValue(key, out QueueState? queue)) {
            MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
            return this.ComputeRemaining(now, now);
        }

        lock(queue.Gate) {
            return this.ComputeRemaining(queue.Tat, this._timeProvider.GetMonotonicTimestamp());
        }
    }

    private long ComputeRemaining(MonotonicTimestamp tat, MonotonicTimestamp now) {
        return GcraMath.ComputeRemaining(tat, now, this._maxBacklogTicks, this._emissionIntervalTicks);
    }

    private sealed class QueueState(MonotonicTimestamp tat) {
        public Lock Gate { get; } = new();
        public MonotonicTimestamp Tat { get; set; } = tat;
        public Reservation? RefundableTail { get; set; }
    }

    private sealed class Reservation(QueueState owner, MonotonicTimestamp startsAt, TimeSpan wait) {
        public QueueState Owner { get; } = owner;
        public MonotonicTimestamp StartsAt { get; } = startsAt;
        public TimeSpan Wait { get; } = wait;
    }

    /// <summary>
    /// Clears tracked queues for new admissions. Already scheduled waits keep their original queue and time.
    /// </summary>
    public void Reset() {
        this._state.Clear();
    }
}