using System.Collections.Immutable;

namespace Wiaoj.DistributedCounter.Internal.Memory;

internal sealed partial class InMemoryCounterStorage {
    private ReceiptLane? _receiptLane;

    /// <summary>
    /// Activates exactly one receipt policy for this process-local storage instance, without changing
    /// ordinary counters or introducing a separate data/receipt service.
    /// </summary>
    internal ReceiptLane OpenReceiptLane(TimeSpan retention, int capacity) {
        return ReceiptLane.Open(this, retention, capacity);
    }

    internal sealed class ReceiptLane {
        internal const int MinimumCapacity = 1;
        internal const int MaximumCapacity = 256;
        internal static readonly TimeSpan MaximumRetention = TimeSpan.FromDays(1);
        private const int MaxKeyCharacters = 256;
        private const int MaxOperationIdCharacters = 64;

        private readonly InMemoryCounterStorage _owner;

        private ImmutableDictionary<ReceiptIdentity, Receipt> _receipts = [];

        private ReceiptLane(InMemoryCounterStorage owner, TimeSpan retention, int capacity) {
            this._owner = owner;
            this.Retention = retention;
            this.Capacity = capacity;
        }

        internal TimeSpan Retention { get; }
        internal int Capacity { get; }

        internal static ReceiptLane Open(InMemoryCounterStorage owner, TimeSpan retention, int capacity) {
            if(retention <= TimeSpan.Zero || retention > MaximumRetention)
                throw new ArgumentOutOfRangeException(nameof(retention), "Receipt retention must be positive and at most one day.");
            if(capacity is < MinimumCapacity or > MaximumCapacity)
                throw new ArgumentOutOfRangeException(
                    nameof(capacity),
                    $"Receipt capacity must be between {MinimumCapacity} and {MaximumCapacity}.");

            owner._transactionGate.EnterWriteLock();
            try {
                if(owner._receiptLane is { } existing) {
                    if(existing.Retention != retention || existing.Capacity != capacity)
                        throw new InvalidOperationException("This storage already has a different receipt retention policy.");
                    return existing;
                }

                ReceiptLane lane = new(owner, retention, capacity);
                // The receipt and snapshot both sample caller-provided time outside this gate.
                // Enable the same opt-in write stamp before the receipt lane can be used.
                Volatile.Write(ref owner._publicationTracking, true);
                owner._receiptLane = lane;
                return lane;
            } finally {
                owner._transactionGate.ExitWriteLock();
            }
        }

        internal ValueTask<ReceiptResult> IncrementAsync(CounterKey key, string operationId, long amount,
            CounterExpiry initialExpiry, CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            if(key.IsEmpty || key.Value.Length > MaxKeyCharacters)
                throw new ArgumentException("The receipt lane requires a bounded initialized physical counter key.", nameof(key));
            if(!IsValidOperationId(operationId))
                throw new ArgumentException("Expected a nonempty bounded ASCII operation ID.", nameof(operationId));
            ReceiptIdentity identity = new(key, operationId);

            for(int attempt = 0; attempt < MaxObservationAttempts; attempt++) {
                cancellationToken.ThrowIfCancellationRequested();
                long version = Volatile.Read(ref this._owner._publicationVersion);
                DateTimeOffset now = this._owner._timeProvider.GetUtcNow();
                cancellationToken.ThrowIfCancellationRequested();
                this._owner._transactionGate.EnterWriteLock();
                try {
                    cancellationToken.ThrowIfCancellationRequested();
                    if(version != Volatile.Read(ref this._owner._publicationVersion)) continue;
                    return ValueTask.FromResult(this.Apply(identity, amount, initialExpiry, now, cancellationToken));
                } finally {
                    this._owner._transactionGate.ExitWriteLock();
                }
            }
            return ValueTask.FromResult(new ReceiptResult(ReceiptStatus.Contended));
        }

        private ReceiptResult Apply(ReceiptIdentity identity, long amount, CounterExpiry initialExpiry, DateTimeOffset now,
            CancellationToken cancellationToken) {
            if(this._receipts.TryGetValue(identity, out Receipt existing) && existing.Deadline > now) {
                return existing.Amount == amount && existing.InitialExpiry == initialExpiry
                    ? new ReceiptResult(ReceiptStatus.Replayed, existing.Result)
                    : new ReceiptResult(ReceiptStatus.PayloadMismatch);
            }

            CounterKey key = identity.Key;
            bool live = this._owner._counters.TryGetValue(key.Value, out CounterEntry current) && current.IsLiveAt(now);
            Int128 candidate = (Int128)(live ? current.Value : 0) + amount;
            if(candidate < long.MinValue || candidate > long.MaxValue) return new(ReceiptStatus.Overflow);

            // Stage bounded immutable state without removing live receipts or changing the counter.
            // With no later admitted write, stale entries stay physically present, but still bounded.
            ImmutableDictionary<ReceiptIdentity, Receipt> next = this._receipts;
            foreach(KeyValuePair<ReceiptIdentity, Receipt> pair in this._receipts) {
                if(pair.Value.Deadline <= now) next = next.Remove(pair.Key);
            }
            if(next.Count >= this.Capacity) return new(ReceiptStatus.CapacityReached);

            CounterValue committed = new((long)candidate);
            CounterEntry updated = new(committed.Value, live ? current.ExpiresAt : Deadline(initialExpiry, now));
            Receipt recorded = new(amount, initialExpiry, committed, now.Add(this.Retention));
            next = next.Add(identity, recorded);

            cancellationToken.ThrowIfCancellationRequested();
            // The exclusive gate also covers all normal mutators and reads. No provider call,
            // allocation in the ledger, callback or cancellation occurs between publications.
            this._owner._counters[key.Value] = updated;
            this._receipts = next;
            this._owner.CompleteMutation();
            return new(ReceiptStatus.Committed, committed);
        }

        private static bool IsValidOperationId(string? id) {
            if(id is null || id.Length is 0 or > MaxOperationIdCharacters) return false;
            foreach(char ch in id) {
                if(!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_' or '.')) return false;
            }
            return true;
        }

        private readonly record struct ReceiptIdentity(CounterKey Key, string OperationId);
        private readonly record struct Receipt(long Amount, CounterExpiry InitialExpiry, CounterValue Result, DateTimeOffset Deadline);
    }

    internal enum ReceiptStatus { Committed, Replayed, PayloadMismatch, CapacityReached, Overflow, Contended }
    internal readonly record struct ReceiptResult(ReceiptStatus Status, CounterValue? Value = null);
}
