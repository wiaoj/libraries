using System.Collections.Concurrent;
using Wiaoj.Preconditions;

namespace Wiaoj.DistributedCounter.Internal.Memory;

/// <summary>
/// Thread-safe in-memory storage for testing and single-instance applications with sliding window expiration.
/// </summary>
internal sealed partial class InMemoryCounterStorage : ICounterBatchOutcomeStorage, IAtomicCounterIncrementStorage, IAtomicCounterGroupLimitStorage, IAtomicCounterTransferStorage, IConsistentCounterReadStorage, IDisposable {
    private readonly ConcurrentDictionary<string, CounterEntry> _counters = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;
    // Scalar operations can still run concurrently. Atomic multi-key transactions exclude them
    // and batch readers over a single publication so no reader observes a half-applied transaction.
    private readonly ReaderWriterLockSlim _transactionGate = new();
    private const int MaxObservationAttempts = 8;
    private long _publicationVersion;
    private bool _publicationTracking;

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryCounterStorage"/> class using the system clock.
    /// </summary>
    public InMemoryCounterStorage() : this(TimeProvider.System) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="InMemoryCounterStorage"/> class with a custom <see cref="TimeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">The time provider used to calculate time-to-live expiration.</param>
    public InMemoryCounterStorage(TimeProvider timeProvider) {
        Preca.ThrowIfNull(timeProvider);
        this._timeProvider = timeProvider;
    }

    // Only null denotes a persistent key; the last representable instant is a valid finite deadline.
    private readonly record struct CounterEntry(long Value, DateTimeOffset? ExpiresAt) {
        internal bool IsLiveAt(DateTimeOffset now) {
            return ExpiresAt is not { } deadline || now < deadline;
        }

        internal TimeSpan? RemainingAt(DateTimeOffset now) {
            return ExpiresAt - now;
        }
    }

    private static DateTimeOffset? Deadline(CounterExpiry expiry, DateTimeOffset now) {
        return expiry.Value is { } ttl ? now.Add(ttl) : null;
    }

    /// <inheritdoc/>
    public ValueTask<CounterValue> AtomicIncrementAsync(CounterKey key, long amount, CounterExpiry expiry, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using MutationLease lease = this.EnterMutation(cancellationToken);
        DateTimeOffset? expiresAt = Deadline(expiry, now);

        CounterEntry entry = this._counters.AddOrUpdate(
            key.Value,
            static (_, state) => new CounterEntry(state.amount, state.expiresAt),
            static (_, current, state) => !current.IsLiveAt(state.now)
                ? new CounterEntry(state.amount, state.expiresAt)
                : new CounterEntry(checked(current.Value + state.amount), current.ExpiresAt),
            (amount, expiresAt, now));

        return new ValueTask<CounterValue>(entry.Value);
    }

    /// <inheritdoc/>
    public ValueTask<CounterValue> GetAsync(CounterKey key, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using SharedStateLease lease = this.EnterShared(cancellationToken);
        if(this._counters.TryGetValue(key.Value, out CounterEntry entry) && entry.IsLiveAt(now)) {
            return new ValueTask<CounterValue>(entry.Value);
        }
        return new ValueTask<CounterValue>(CounterValue.Zero);
    }

    /// <summary>
    /// Retrieves the remaining time-to-live for a counter key.
    /// </summary>
    /// <param name="key">The counter key to inspect.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>
    /// The remaining TTL, or <see langword="null"/> when the key does not exist, has already
    /// expired, or was stored with <see cref="CounterExpiry.Infinite"/> (mirrors Redis's
    /// <c>PTTL</c>/<c>KeyTimeToLiveAsync</c> semantics for a key with no expiration).
    /// </returns>
    public ValueTask<TimeSpan?> GetTtlAsync(CounterKey key, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using SharedStateLease lease = this.EnterShared(cancellationToken);

        if(!this._counters.TryGetValue(key.Value, out CounterEntry entry) || !entry.IsLiveAt(now)) {
            return new ValueTask<TimeSpan?>((TimeSpan?)null);
        }

        return new ValueTask<TimeSpan?>(entry.RemainingAt(now));
    }

    /// <inheritdoc/>
    public ValueTask DeleteAsync(CounterKey key, CancellationToken cancellationToken) {
        using MutationLease lease = this.EnterMutation(cancellationToken);

        this._counters.TryRemove(key.Value, out _);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask SetAsync(CounterKey key, CounterValue value, CounterExpiry expiry, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using MutationLease lease = this.EnterMutation(cancellationToken);
        DateTimeOffset? expiresAt = Deadline(expiry, now);
        this._counters[key.Value] = new CounterEntry(value.Value, expiresAt);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask IncrementAtomicallyAsync(ReadOnlyMemory<CounterUpdate> updates,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        CounterUpdate[] plan = CaptureAtomicPlan(updates, resultDestination, static update => update.Key);
        int count = plan.Length;
        if(count == 0) return ValueTask.CompletedTask;

        CounterEntry[] next = new CounterEntry[count];
        Span<CounterValue> destination = resultDestination.Span;

        // Virtual time and caller-owned memory are acquired before the storage gate.
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        cancellationToken.ThrowIfCancellationRequested();
        this._transactionGate.EnterWriteLock();
        try {
            cancellationToken.ThrowIfCancellationRequested();
            for(int i = 0; i < count; i++) {
                CounterUpdate update = plan[i];
                if(this._counters.TryGetValue(update.Key.Value, out CounterEntry current) && current.IsLiveAt(now)) {
                    next[i] = new(checked(current.Value + update.Amount), current.ExpiresAt);
                } else {
                    next[i] = new(update.Amount, Deadline(update.Expiry, now));
                }
            }

            // Once committed, ignore later cancellation and return the installed values. Readers
            // and writers cannot enter between publications; no user code runs in this loop.
            cancellationToken.ThrowIfCancellationRequested();
            for(int i = 0; i < count; i++) {
                this._counters[plan[i].Key.Value] = next[i];
                destination[i] = new(next[i].Value);
            }
        } finally {
            this.CompleteMutation();
            this._transactionGate.ExitWriteLock();
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask<CounterGroupLimitResult> TryIncrementAtomicallyAsync(ReadOnlyMemory<CounterLimitUpdate> updates,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        CounterLimitUpdate[] plan = CaptureAtomicPlan(updates, resultDestination, static update => update.Key);
        PlanOutcome outcome = this.ApplyBoundedPlan(plan, resultDestination, null, cancellationToken);
        if(outcome.IsApplied) return ValueTask.FromResult(new CounterGroupLimitResult(new CounterGroupLimitApplied()));

        CounterGroupLimitRejectionReason reason = outcome.Rejection switch {
            PlanRejection.Int64Overflow => CounterGroupLimitRejectionReason.Int64Overflow,
            PlanRejection.CeilingExceeded => CounterGroupLimitRejectionReason.CeilingExceeded,
            _ => throw new InvalidOperationException($"A limit operation cannot reject with {outcome.Rejection}.")
        };
        return ValueTask.FromResult(new CounterGroupLimitResult(new CounterGroupLimitRejection(outcome.Key, reason)));
    }

    /// <inheritdoc/>
    public ValueTask<CounterTransferResult> TryTransferAsync(CounterTransfer transfer,
        Memory<CounterValue> resultDestination, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if(transfer.Amount <= 0)
            throw new ArgumentOutOfRangeException(nameof(transfer), "The transfer amount must be positive.");
        if(transfer.Source.IsEmpty || transfer.Destination.IsEmpty || transfer.Source == transfer.Destination)
            throw new ArgumentException("A transfer requires distinct initialized physical keys.", nameof(transfer));
        if(resultDestination.Length < 2)
            throw new ArgumentException("Two output slots are required for a transfer.", nameof(resultDestination));

        CounterLimitUpdate[] plan = [
            new(transfer.Source, -transfer.Amount, long.MaxValue, CounterExpiry.Infinite),
            new(transfer.Destination, transfer.Amount, transfer.DestinationCeiling ?? long.MaxValue,
                transfer.DestinationInitialExpiry)
        ];
        PlanOutcome outcome = this.ApplyBoundedPlan(plan, resultDestination, transfer.SourceMinimum, cancellationToken);
        if(outcome.IsApplied) return ValueTask.FromResult(new CounterTransferResult(new CounterTransferApplied()));

        CounterTransferRejectionReason reason = outcome.Rejection switch {
            PlanRejection.Int64Overflow => CounterTransferRejectionReason.Int64Overflow,
            PlanRejection.CeilingExceeded => CounterTransferRejectionReason.CeilingExceeded,
            PlanRejection.SourceMissing => CounterTransferRejectionReason.SourceMissing,
            PlanRejection.FloorNotMet => CounterTransferRejectionReason.FloorNotMet,
            _ => throw new InvalidOperationException($"A transfer cannot reject with {outcome.Rejection}.")
        };
        return ValueTask.FromResult(new CounterTransferResult(new CounterTransferRejection(outcome.Key, reason)));
    }

    private enum PlanRejection { Int64Overflow, CeilingExceeded, SourceMissing, FloorNotMet, Applied }

    private readonly record struct PlanOutcome(CounterKey Key, PlanRejection Rejection) {
        public bool IsApplied => this.Rejection == PlanRejection.Applied;
    }

    // Only transfers set sourceMinimum. Their first entry is the debit and must already exist.
    private PlanOutcome ApplyBoundedPlan(CounterLimitUpdate[] plan,
        Memory<CounterValue> resultDestination, long? sourceMinimum, CancellationToken cancellationToken) {
        if(plan.Length == 0) return new(default, PlanRejection.Applied);

        CounterEntry[] next = new CounterEntry[plan.Length];
        Span<CounterValue> destination = resultDestination.Span;
        // Resolve virtual time and caller-owned memory before entering the storage gate.
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        cancellationToken.ThrowIfCancellationRequested();
        this._transactionGate.EnterWriteLock();
        try {
            cancellationToken.ThrowIfCancellationRequested();
            for(int i = 0; i < plan.Length; i++) {
                CounterLimitUpdate update = plan[i];
                bool live = this._counters.TryGetValue(update.Key.Value, out CounterEntry current) && current.IsLiveAt(now);
                Int128 candidate = (Int128)(live ? current.Value : 0) + update.Amount;
                if(candidate < long.MinValue || candidate > long.MaxValue) {
                    return new(update.Key, PlanRejection.Int64Overflow);
                }
                if(i == 0 && sourceMinimum is long minimum) {
                    if(!live) return new(update.Key, PlanRejection.SourceMissing);
                    if(candidate < minimum) return new(update.Key, PlanRejection.FloorNotMet);
                }
                if(candidate > update.Ceiling) {
                    return new(update.Key, PlanRejection.CeilingExceeded);
                }
                next[i] = new((long)candidate, live ? current.ExpiresAt : Deadline(update.Expiry, now));
            }

            cancellationToken.ThrowIfCancellationRequested();
            for(int i = 0; i < plan.Length; i++) {
                this._counters[plan[i].Key.Value] = next[i];
                destination[i] = new(next[i].Value);
            }
            return new(default, PlanRejection.Applied);
        } finally {
            this.CompleteMutation();
            this._transactionGate.ExitWriteLock();
        }
    }

    private static TUpdate[] CaptureAtomicPlan<TUpdate>(ReadOnlyMemory<TUpdate> updates,
        Memory<CounterValue> resultDestination, Func<TUpdate, CounterKey> selectKey) {
        int count = updates.Length;
        if(count > IAtomicCounterIncrementStorage.MaxKeys)
            throw new ArgumentOutOfRangeException(nameof(updates), "Too many keys for an atomic operation.");
        if(resultDestination.Length < count)
            throw new ArgumentException("One output slot is required per key.", nameof(resultDestination));
        if(count == 0) return [];

        TUpdate[] plan = updates.ToArray();
        HashSet<string> keys = new(count, StringComparer.Ordinal);
        foreach(TUpdate update in plan) {
            CounterKey key = selectKey(update);
            if(key.IsEmpty || !keys.Add(key.Value))
                throw new ArgumentException("Counter keys must be initialized and distinct.", nameof(updates));
        }
        return plan;
    }

    /// <inheritdoc/>
    public ValueTask<CounterSnapshotStatus> TryReadSnapshotAsync(ReadOnlyMemory<CounterKey> keys,
        Memory<CounterValue?> destination, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if(keys.Length > IConsistentCounterReadStorage.MaxKeys)
            throw new ArgumentOutOfRangeException(nameof(keys), "Too many keys for a snapshot.");
        if(destination.Length < keys.Length)
            throw new ArgumentException("One output slot is required per key.", nameof(destination));
        if(keys.IsEmpty) return ValueTask.FromResult(CounterSnapshotStatus.Captured);

        CounterKey[] requested = keys.ToArray();
        HashSet<CounterKey> unique = new(requested.Length, CounterKey.OrdinalComparer);
        foreach(CounterKey key in requested) {
            if(key.IsEmpty || !unique.Add(key))
                throw new ArgumentException("Snapshot keys must be initialized and distinct.", nameof(keys));
        }

        Span<CounterValue?> output = destination.Span;
        this.EnablePublicationTracking(cancellationToken);
        for(int attempt = 0; attempt < MaxObservationAttempts; attempt++) {
            cancellationToken.ThrowIfCancellationRequested();
            long version = Volatile.Read(ref this._publicationVersion);
            // A custom clock can re-enter storage. Do not call it under the gate. All mutation
            // paths stamp before releasing their lock, so an unchanged stamp at exclusive
            // acquisition means the complete state is the one from the clock sample.
            DateTimeOffset sampled = this._timeProvider.GetUtcNow();
            cancellationToken.ThrowIfCancellationRequested();
            this._transactionGate.EnterWriteLock();
            try {
                cancellationToken.ThrowIfCancellationRequested();
                if(version != Volatile.Read(ref this._publicationVersion)) continue;

                for(int i = 0; i < requested.Length; i++) {
                    output[i] = this._counters.TryGetValue(requested[i].Value, out CounterEntry entry) && entry.IsLiveAt(sampled)
                        ? new CounterValue(entry.Value) : null;
                }
                return ValueTask.FromResult(CounterSnapshotStatus.Captured);
            } finally {
                this._transactionGate.ExitWriteLock();
            }
        }
        return ValueTask.FromResult(CounterSnapshotStatus.Contended);
    }

    private void EnablePublicationTracking(CancellationToken cancellationToken) {
        if(Volatile.Read(ref this._publicationTracking)) return;
        cancellationToken.ThrowIfCancellationRequested();
        this._transactionGate.EnterWriteLock();
        try {
            cancellationToken.ThrowIfCancellationRequested();
            // Every earlier mutation has released its lease; every later mutation will
            // see the sticky flag while still holding the shared or exclusive gate.
            if(!this._publicationTracking) Volatile.Write(ref this._publicationTracking, true);
        } finally {
            this._transactionGate.ExitWriteLock();
        }
    }

    private void CompleteMutation() {
        // Never dirty a shared version counter on a storage instance that has not
        // opted into snapshots or receipts. Call while still holding the mutation gate.
        if(Volatile.Read(ref this._publicationTracking)) Interlocked.Increment(ref this._publicationVersion);
    }

    private MutationLease EnterMutation(CancellationToken cancellationToken) {
        return new(this, this.EnterShared(cancellationToken));
    }

    private readonly struct MutationLease(InMemoryCounterStorage owner, SharedStateLease lease) : IDisposable {
        public void Dispose() {
            // A faulting batch can still have written earlier items, so stamp on every exit.
            owner.CompleteMutation();
            lease.Dispose();
        }
    }

    private SharedStateLease EnterShared(CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        this._transactionGate.EnterReadLock();
        if(cancellationToken.IsCancellationRequested) {
            this._transactionGate.ExitReadLock();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return new(this._transactionGate);
    }

    private readonly struct SharedStateLease(ReaderWriterLockSlim gate) : IDisposable {
        public void Dispose() {
            gate.ExitReadLock();
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        this._transactionGate.Dispose();
    }

    /// <inheritdoc/>
    public ValueTask BatchIncrementAsync(ReadOnlyMemory<CounterUpdate> updates, Memory<long> resultDestination, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        ReadOnlySpan<CounterUpdate> span = updates.Span;
        Span<long> dest = resultDestination.Span;
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using MutationLease lease = this.EnterMutation(cancellationToken);

        for(int i = 0; i < span.Length; i++) {
            // Checked per-iteration too: a batch can be large enough that a mid-batch
            // cancellation request should stop further mutation rather than run to completion.
            cancellationToken.ThrowIfCancellationRequested();

            CounterUpdate update = span[i];
            long amount = update.Amount;
            DateTimeOffset? expiresAt = Deadline(update.Expiry, now);

            CounterEntry entry = this._counters.AddOrUpdate(
                update.Key.Value,
                static (_, state) => new CounterEntry(state.amount, state.expiresAt),
                static (_, current, state) => !current.IsLiveAt(state.now)
                    ? new CounterEntry(state.amount, state.expiresAt)
                    : new CounterEntry(checked(current.Value + state.amount), current.ExpiresAt),
                (amount, expiresAt, now));

            dest[i] = entry.Value;
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask BatchIncrementWithOutcomesAsync(
        ReadOnlyMemory<CounterUpdate> updates, Memory<CounterBatchOutcome> outcomes, CancellationToken cancellationToken) {
        if(outcomes.Length < updates.Length) {
            throw new ArgumentException("One outcome slot is required for each update.", nameof(outcomes));
        }

        // Leave any yet-unattempted entry unambiguously retryable on cancellation.
        outcomes.Span[..updates.Length].Fill(new(CounterBatchOutcomeStatus.NotApplied, 0));
        for(int i = 0; i < updates.Length; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            CounterUpdate update = updates.Span[i];
            outcomes.Span[i] = default;
            try {
                CounterValue result = AtomicIncrementAsync(update.Key, update.Amount, update.Expiry, CancellationToken.None).Result;
                outcomes.Span[i] = new(CounterBatchOutcomeStatus.Applied, result.Value);
            } catch(OverflowException) {
                // A checked sum cannot publish a dictionary entry or change its expiration.
                outcomes.Span[i] = new(CounterBatchOutcomeStatus.NotApplied, 0);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask<IDictionary<CounterKey, CounterValue>> GetManyAsync(IEnumerable<CounterKey> keys, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);
        // The input may be user code; do not run its iterator while holding the storage gate.
        CounterKey[] requested = [.. keys];
        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<CounterKey, CounterValue> result = [];
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using SharedStateLease lease = this.EnterShared(cancellationToken);

        foreach(CounterKey key in requested) {
            long val = this._counters.TryGetValue(key.Value, out CounterEntry v) && v.IsLiveAt(now) ? v.Value : 0;
            result[key] = new CounterValue(val);
        }
        return new ValueTask<IDictionary<CounterKey, CounterValue>>(result);
    }

    /// <inheritdoc/>
    public ValueTask GetManyAsync(ReadOnlyMemory<CounterKey> keys, Memory<CounterValue> destination, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        ReadOnlySpan<CounterKey> span = keys.Span;
        Span<CounterValue> dest = destination.Span;
        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using SharedStateLease lease = this.EnterShared(cancellationToken);

        for(int i = 0; i < span.Length; i++) {
            string keyVal = span[i].Value;
            long val = this._counters.TryGetValue(keyVal, out CounterEntry v) && v.IsLiveAt(now) ? v.Value : 0;
            dest[i] = new CounterValue(val);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask<CounterLimitResult> TryIncrementAsync(CounterKey key, long amount, long limit, CounterExpiry expiry, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using MutationLease lease = this.EnterMutation(cancellationToken);
        DateTimeOffset? expiresAt = Deadline(expiry, now);

        while(!cancellationToken.IsCancellationRequested) {
            bool exists = this._counters.TryGetValue(key.Value, out CounterEntry current);

            bool isExpired = exists && !current.IsLiveAt(now);
            long startValue = (!exists || isExpired) ? 0 : current.Value;

            Int128 candidate = (Int128)startValue + amount;
            if(candidate < long.MinValue || candidate > long.MaxValue || candidate > limit) {
                TimeSpan? deniedTtl = (exists && !isExpired) ? current.RemainingAt(now) : null;
                return new ValueTask<CounterLimitResult>(
                    new CounterLimitResult(IsAllowed: false, CurrentValue: startValue, Remaining: 0, Ttl: deniedTtl));
            }

            long nextValue = (long)candidate;
            CounterEntry nextEntry = new(nextValue, (!exists || isExpired) ? expiresAt : current.ExpiresAt);

            if(!exists || isExpired) {
                if(isExpired) {
                    if(this._counters.TryUpdate(key.Value, nextEntry, current)) {
                        return new ValueTask<CounterLimitResult>(
                            new CounterLimitResult(IsAllowed: true, CurrentValue: nextValue, Remaining: long.CreateSaturating((Int128)limit - nextValue), Ttl: nextEntry.RemainingAt(now)));
                    }
                } else if(this._counters.TryAdd(key.Value, nextEntry)) {
                    return new ValueTask<CounterLimitResult>(
                        new CounterLimitResult(IsAllowed: true, CurrentValue: nextValue, Remaining: long.CreateSaturating((Int128)limit - nextValue), Ttl: nextEntry.RemainingAt(now)));
                }
            } else {
                if(this._counters.TryUpdate(key.Value, nextEntry, current)) {
                    return new ValueTask<CounterLimitResult>(
                        new CounterLimitResult(IsAllowed: true, CurrentValue: nextValue, Remaining: long.CreateSaturating((Int128)limit - nextValue), Ttl: nextEntry.RemainingAt(now)));
                }
            }
        }

        return ValueTask.FromCanceled<CounterLimitResult>(cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<CounterLimitResult> TryDecrementAsync(CounterKey key, long amount, long minLimit, CounterExpiry expiry, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using MutationLease lease = this.EnterMutation(cancellationToken);
        DateTimeOffset? expiresAt = Deadline(expiry, now);

        while(!cancellationToken.IsCancellationRequested) {
            bool exists = this._counters.TryGetValue(key.Value, out CounterEntry current);
            bool isExpired = exists && !current.IsLiveAt(now);
            long startValue = (!exists || isExpired) ? 0 : current.Value;

            Int128 candidate = (Int128)startValue - amount;
            if(candidate < long.MinValue || candidate > long.MaxValue || candidate < minLimit) {
                TimeSpan? deniedTtl = (exists && !isExpired) ? current.RemainingAt(now) : null;
                return new ValueTask<CounterLimitResult>(
                    new CounterLimitResult(IsAllowed: false, CurrentValue: startValue, Remaining: 0, Ttl: deniedTtl));
            }

            long nextValue = (long)candidate;
            CounterEntry nextEntry = new(nextValue, (!exists || isExpired) ? expiresAt : current.ExpiresAt);

            if(!exists || isExpired) {
                if(isExpired) {
                    if(this._counters.TryUpdate(key.Value, nextEntry, current)) {
                        return new ValueTask<CounterLimitResult>(
                            new CounterLimitResult(IsAllowed: true, CurrentValue: nextValue, Remaining: long.CreateSaturating((Int128)nextValue - minLimit), Ttl: nextEntry.RemainingAt(now)));
                    }
                } else if(this._counters.TryAdd(key.Value, nextEntry)) {
                    return new ValueTask<CounterLimitResult>(
                        new CounterLimitResult(IsAllowed: true, CurrentValue: nextValue, Remaining: long.CreateSaturating((Int128)nextValue - minLimit), Ttl: nextEntry.RemainingAt(now)));
                }
            } else {
                if(this._counters.TryUpdate(key.Value, nextEntry, current)) {
                    return new ValueTask<CounterLimitResult>(
                        new CounterLimitResult(IsAllowed: true, CurrentValue: nextValue, Remaining: long.CreateSaturating((Int128)nextValue - minLimit), Ttl: nextEntry.RemainingAt(now)));
                }
            }
        }

        return ValueTask.FromCanceled<CounterLimitResult>(cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<bool> TryCompareExchangeAsync(
        CounterKey key,
        CounterValue expectedValue,
        CounterValue newValue,
        CounterExpiry expiry,
        CancellationToken cancellationToken) {

        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = this._timeProvider.GetUtcNow();
        using MutationLease lease = this.EnterMutation(cancellationToken);
        DateTimeOffset? expiresAt = Deadline(expiry, now);

        while(!cancellationToken.IsCancellationRequested) {
            bool exists = this._counters.TryGetValue(key.Value, out CounterEntry current);
            bool isExpired = exists && !current.IsLiveAt(now);
            long startValue = (!exists || isExpired) ? 0 : current.Value;

            if(startValue != expectedValue.Value) {
                return new ValueTask<bool>(false);
            }

            CounterEntry newEntry = new(newValue.Value, expiresAt);

            if(!exists || isExpired) {
                if(isExpired) {
                    if(this._counters.TryUpdate(key.Value, newEntry, current)) {
                        return new ValueTask<bool>(true);
                    }
                } else if(this._counters.TryAdd(key.Value, newEntry)) {
                    return new ValueTask<bool>(true);
                }
            } else {
                if(this._counters.TryUpdate(key.Value, newEntry, current)) {
                    return new ValueTask<bool>(true);
                }
            }
        }

        return ValueTask.FromCanceled<bool>(cancellationToken);
    }
}