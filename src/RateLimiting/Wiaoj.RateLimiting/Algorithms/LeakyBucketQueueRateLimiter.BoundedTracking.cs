using System.Collections.Concurrent;
using Wiaoj.Primitives;
using Wiaoj.RateLimiting.Diagnostics;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed partial class LeakyBucketQueueRateLimiter {
    internal const int MaxPruneExaminations = 64;

    internal int RetainedEntryCount {
        get {
            if(this._tracking is not { } tracking) {
                return this._state.Count;
            }
            lock(tracking.Gate) {
                return tracking.Count;
            }
        }
    }

    /// <summary>Reclaims idle, drained identities from the bounded queue. Examines at most 64 identities per call.</summary>
    /// <remarks>Call periodically on the owning application if cleanup is needed without traffic. Unbounded queues return zero.</remarks>
    /// <returns>The number of tracked identities reclaimed by this pass.</returns>
    public int PruneIdle() {
        if(this._tracking is not { } tracking) {
            return 0;
        }

        int removed;
        lock(tracking.Gate) {
            removed = tracking.PruneUnderGate(this._timeProvider.GetMonotonicTimestamp());
        }
        RateLimitingMetrics.RecordPartitions(this._policyName, removed, saturated: false);
        return removed;
    }

    private RateLimitDecision? TryTrackCold(
        BoundedTracking tracking, string key, TimeSpan increment, CancellationToken cancellationToken) {
        int removed = 0;
        RateLimitDecision decision;
        lock(tracking.Gate) {
            if(cancellationToken.IsCancellationRequested) {
                return RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled);
            }

            MonotonicTimestamp now = this._timeProvider.GetMonotonicTimestamp();
            if(cancellationToken.IsCancellationRequested) {
                return RateLimitDecision.Denied(RateLimitRejectionReason.AcquisitionCanceled);
            }
            if(this._state.ContainsKey(key)) {
                return null;
            }

            if(tracking.IsFull) {
                removed = tracking.PruneUnderGate(now);
            }
            if(tracking.IsFull) {
                decision = RateLimitDecision.Denied(RateLimitRejectionReason.PartitionLimitReached);
            }
            else {
                MonotonicTimestamp tat = now + increment;
                tracking.AddUnderGate(key, new QueueState(tat, tracking.Gate));
                decision = RateLimitDecision.Allowed(this.ComputeRemaining(tat, now));
            }
        }

        RateLimitingMetrics.RecordPartitions(
            this._policyName, removed, decision.RejectionReason == RateLimitRejectionReason.PartitionLimitReached);
        return decision;
    }

    // Bounded owners and their index share this gate. Unbounded owners retain per-key gates.
    private sealed class BoundedTracking(ConcurrentDictionary<string, QueueState> queues, int limit) {
        private readonly LinkedList<Entry> _active = [];
        private LinkedListNode<Entry>? _next;
        private int _detached;

        public Lock Gate { get; } = new();
        public bool IsFull => this.Count >= limit;
        public int Count => this._active.Count + this._detached;

        public void AddUnderGate(string key, QueueState queue) {
            if(!queues.TryAdd(key, queue)) {
                throw new InvalidOperationException("The tracked queue must not already exist.");
            }
            var node = this._active.AddLast(new Entry(key, queue));
            this._next ??= node;
        }

        public int PruneUnderGate(MonotonicTimestamp now) {
            int removed = 0;
            int budget = Math.Min(MaxPruneExaminations, this._active.Count);
            for(int examined = 0; examined < budget && this._next is { } node; examined++) {
                this._next = node.Next ?? this._active.First;
                QueueState queue = node.Value.Queue;
                if(queue.Pending != 0 || queue.Tat > now) {
                    continue;
                }

                if(!queues.TryRemove(new KeyValuePair<string, QueueState>(node.Value.Key, queue))) {
                    throw new InvalidOperationException("The tracked queue must still own its key.");
                }
                queue.Retired = true;
                this._active.Remove(node);
                if(this._active.Count == 0) {
                    this._next = null;
                }
                removed++;
            }
            return removed;
        }

        public void SettleUnderGate(QueueState queue) {
            // Pruned queues have no pending operations; a retired pending owner was detached by Reset.
            if(--queue.Pending == 0 && queue.Retired) {
                this._detached--;
            }
        }

        public void ResetUnderGate() {
            foreach(Entry entry in this._active) {
                entry.Queue.Retired = true;
                if(entry.Queue.Pending != 0) {
                    this._detached++;
                }
            }
            queues.Clear();
            this._active.Clear();
            this._next = null;
        }

        private readonly record struct Entry(string Key, QueueState Queue);
    }
}
