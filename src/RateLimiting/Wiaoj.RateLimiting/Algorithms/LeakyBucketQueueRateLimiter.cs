using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Collections.Concurrent;
using Wiaoj.Extensions;
using Wiaoj.Preconditions;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;
using Wiaoj.RateLimiting.Internal;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// A leaky-bucket-as-queue traffic shaping <see cref="IRateLimitAlgorithm"/> that smooths bursts by delaying admitted requests.
/// Utilizes <see cref="MonotonicTimestamp"/> to guarantee immune operation against system wall-clock skew and NTP corrections.
/// </summary>
/// <remarks>Cancellation before a slot starts refunds it only while it is the latest reservation. Other reservations keep their scheduled times.</remarks>
public sealed partial class LeakyBucketQueueRateLimiter : IRateLimitAlgorithm {
    private const string AlgorithmName = "LeakyBucketQueue";
    private readonly int _capacity;
    private readonly long _emissionIntervalTicks;
    private readonly long _maxBacklogTicks;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<LeakyBucketQueueRateLimiter> _logger;
    private readonly string _policyName;
    private readonly ConcurrentDictionary<string, QueueState> _state = new(StringComparer.Ordinal);
    private readonly BoundedTracking? _tracking;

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
        ILogger<LeakyBucketQueueRateLimiter> logger)
        : this(capacity, period, null, timeProvider, logger) { }

    /// <summary>Creates a traffic-shaping queue with a hard limit on retained keys.</summary>
    /// <param name="capacity">The maximum queue backlog capacity before requests are rejected.</param>
    /// <param name="period">The duration required for a full backlog to drain to empty.</param>
    /// <param name="maxTrackedKeys">Positive maximum tracked keys, including queues detached by reset that still have pending waits.</param>
    public LeakyBucketQueueRateLimiter(int capacity, TimeSpan period, int maxTrackedKeys)
        : this(capacity, period, maxTrackedKeys, TimeProvider.System) { }

    /// <summary>Creates a bounded traffic-shaping queue with the supplied clock.</summary>
    /// <param name="capacity">The maximum queue backlog capacity before requests are rejected.</param>
    /// <param name="period">The duration required for a full backlog to drain to empty.</param>
    /// <param name="maxTrackedKeys">Positive maximum tracked keys, including queues detached by reset that still have pending waits.</param>
    /// <param name="timeProvider">Clock used for scheduling and reclamation.</param>
    public LeakyBucketQueueRateLimiter(int capacity, TimeSpan period, int maxTrackedKeys, TimeProvider timeProvider)
        : this(capacity, period, maxTrackedKeys, timeProvider, NullLogger<LeakyBucketQueueRateLimiter>.Instance) { }

    internal LeakyBucketQueueRateLimiter(
        int capacity, TimeSpan period, int? maxTrackedKeys, TimeProvider timeProvider,
        ILogger<LeakyBucketQueueRateLimiter> logger, string? policyName = null) {
        Preca.ThrowIfNegativeOrZero(capacity);
        Preca.ThrowIfNegativeOrZero(period);
        Preca.ThrowIfNull(timeProvider);
        Preca.ThrowIfNull(logger);

        this._capacity = capacity;
        this._emissionIntervalTicks = period.Ticks / capacity;
        this._maxBacklogTicks = this._emissionIntervalTicks * capacity;
        this._timeProvider = timeProvider;
        this._logger = logger;
        this._policyName = policyName ?? RateLimitingTracing.DefaultPolicyName;
        if(maxTrackedKeys is int max) {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max, nameof(maxTrackedKeys));
            this._tracking = new BoundedTracking(this._state, max);
        }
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
            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, denied, this._policyName);
            return ValueTask.FromResult(denied);
        }

        TimeSpan increment = TimeSpan.FromTicks(this._emissionIntervalTicks * cost);
        while(!cancellationToken.IsCancellationRequested) {
            if(!this._state.TryGetValue(key, out QueueState? queue)) {
                if(this._tracking is { } tracking) {
                    var attempted = this.TryTrackCold(tracking, key, increment, cancellationToken);
                    if(attempted is not { } coldDecision) {
                        continue;
                    }
                    if(coldDecision.RejectionReason == RateLimitRejectionReason.AcquisitionCanceled) {
                        return ValueTask.FromResult(coldDecision);
                    }
                    if(coldDecision.RejectionReason == RateLimitRejectionReason.PartitionLimitReached) {
                        RateLimitingMetrics.RecordDecision(this._policyName, AlgorithmName, coldDecision, cost);
                    }
                    else {
                        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, coldDecision, this._policyName);
                    }
                    return ValueTask.FromResult(coldDecision);
                }

                MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
                if(cancellationToken.IsCancellationRequested) {
                    break;
                }
                MonotonicTimestamp tat = now + increment;
                if(!this._state.TryAdd(key, new QueueState(tat))) {
                    continue;
                }

                RateLimitDecision first = RateLimitDecision.Allowed(this.ComputeRemaining(tat, now));
                RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, first, this._policyName);
                return ValueTask.FromResult(first);
            }

            Reservation? reservation = null;
            RateLimitDecision decision = default;
            lock(queue.Gate) {
                if(cancellationToken.IsCancellationRequested) {
                    break;
                }
                if(queue.Retired) {
                    continue;
                }

                MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
                if(cancellationToken.IsCancellationRequested) {
                    break;
                }
                if(queue.Retired) {
                    continue;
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
                        if(this._tracking is not null) {
                            queue.Pending++;
                        }
                    }
                }
            }

            if(reservation is not null) {
                try {
                    RateLimitingDiagnostics.RecordQueueSuspended(this._logger, AlgorithmName, cost, reservation.Wait, this._policyName);
                }
                catch {
                    this.AbandonReservation(reservation);
                    throw;
                }
                return new ValueTask<RateLimitDecision>(this.WaitForTurnAsync(cost, reservation, cancellationToken));
            }

            RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, decision, this._policyName);
            return ValueTask.FromResult(decision);
        }

        return ValueTask.FromResult(RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled));
    }

    private async Task<RateLimitDecision> WaitForTurnAsync(
        int cost,
        Reservation reservation,
        CancellationToken cancellationToken) {
        TimeSpan actualElapsed;
        try {
            long startTimestamp = this._timeProvider.GetTimestamp();
            await this._timeProvider.Delay(reservation.Wait, cancellationToken).ConfigureAwait(false);
            actualElapsed = this._timeProvider.GetElapsedTime(startTimestamp);
        }
        catch(OperationCanceledException) {
            this.SettleReservation(reservation, canceled: true);
            RateLimitingDiagnostics.RecordQueueCancelled(this._logger, AlgorithmName, cost);
            throw;
        }
        catch {
            this.AbandonReservation(reservation);
            throw;
        }

        long remaining = this.SettleReservation(reservation, canceled: false);
        RateLimitingDiagnostics.RecordQueueReleased(this._logger, AlgorithmName, actualElapsed);

        RateLimitDecision decision = RateLimitDecision.Allowed(remaining);
        RateLimitingDiagnostics.RecordDecision(this._logger, AlgorithmName, cost, decision, this._policyName);
        return decision;
    }

    private long SettleReservation(Reservation reservation, bool canceled) {
        QueueState queue = reservation.Owner;
        lock(queue.Gate) {
            try {
                MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
                // A predecessor must not move a successor's already promised slot.
                if(canceled && ReferenceEquals(queue.RefundableTail, reservation) && now < reservation.StartsAt) {
                    queue.Tat = reservation.StartsAt;
                }
                return this.ComputeRemaining(queue.Tat, now);
            }
            finally {
                this.ReleaseReservationUnderGate(reservation);
            }
        }
    }

    private void AbandonReservation(Reservation reservation) {
        lock(reservation.Owner.Gate) {
            this.ReleaseReservationUnderGate(reservation);
        }
    }

    private void ReleaseReservationUnderGate(Reservation reservation) {
        QueueState queue = reservation.Owner;
        if(ReferenceEquals(queue.RefundableTail, reservation)) {
            queue.RefundableTail = null;
        }
        this._tracking?.SettleUnderGate(queue);
    }

    private long ReadRemaining(string key) {
        if(this._tracking is { } tracking) {
            lock(tracking.Gate) {
                MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
                return this.ComputeRemaining(
                    this._state.TryGetValue(key, out QueueState? current) ? current.Tat : now, now);
            }
        }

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

    private sealed class QueueState(MonotonicTimestamp tat, Lock? gate = null) {
        public Lock Gate { get; } = gate ?? new();
        public MonotonicTimestamp Tat { get; set; } = tat;
        public Reservation? RefundableTail { get; set; }
        public int Pending { get; set; }
        public bool Retired { get; set; }
    }

    private sealed class Reservation(QueueState owner, MonotonicTimestamp startsAt, TimeSpan wait) {
        public QueueState Owner { get; } = owner;
        public MonotonicTimestamp StartsAt { get; } = startsAt;
        public TimeSpan Wait { get; } = wait;
    }

    /// <summary>
    /// Clears tracked queues for new admissions. Already scheduled waits keep their original queue and time.
    /// Detached queues still count toward the bounded limit until their last wait settles.
    /// </summary>
    public void Reset() {
        if(this._tracking is not { } tracking) {
            this._state.Clear();
            return;
        }

        lock(tracking.Gate) {
            tracking.ResetUnderGate();
        }
    }
}