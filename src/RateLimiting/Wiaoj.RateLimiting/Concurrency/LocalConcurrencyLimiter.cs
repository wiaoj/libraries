using System.Diagnostics.CodeAnalysis;
using Wiaoj.Preconditions;

#pragma warning disable IDE0130 // Namespace does not match folder structure - Public API is intentionally grouped under the package root namespace; folders only organize the implementation.
namespace Wiaoj.RateLimiting;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Fail-fast, process-local limit on the number of in-flight operations per key.</summary>
/// <remarks>Share one instance across callers of the same policy. No queue, time quota or distributed state is used.</remarks>
public sealed class LocalConcurrencyLimiter {
    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _active = new(StringComparer.Ordinal);
    private readonly int _permitsPerKey;
    private readonly int _maxActiveKeys;

    /// <summary>Creates a limiter with positive per-key and active-key limits.</summary>
    /// <param name="permitsPerKey">Maximum concurrent acquisitions for a single key.</param>
    /// <param name="maxActiveKeys">Maximum distinct keys with at least one live lease. Existing keys can still acquire when this cap is reached.</param>
    public LocalConcurrencyLimiter(int permitsPerKey, int maxActiveKeys) {
        Preca.ThrowIfNegativeOrZero(permitsPerKey);
        Preca.ThrowIfNegativeOrZero(maxActiveKeys);
        this._permitsPerKey = permitsPerKey;
        this._maxActiveKeys = maxActiveKeys;
    }

    /// <summary>Tries to reserve one slot without waiting for capacity.</summary>
    /// <param name="key">Nonempty ordinal partition key.</param>
    /// <param name="lease">The reservation to dispose once the operation ends, or null on refusal.</param>
    /// <param name="cancellationToken">Cancellation before admission; cancellation after admission does not release the lease.</param>
    /// <returns>True when a reservation was acquired; false when either configured limit would be exceeded.</returns>
    public bool TryAcquire(string key, [NotNullWhen(true)] out Lease? lease, CancellationToken cancellationToken) =>
        TryAcquire(key, out lease, out _, cancellationToken);

    /// <summary>Tries to reserve a lease and distinguishes key saturation from per-key permit exhaustion.</summary>
    public bool TryAcquire(string key, [NotNullWhen(true)] out Lease? lease, out RateLimitDecision decision, CancellationToken cancellationToken) {
        Preca.ThrowIfNullOrEmpty(key);
        lock(this._gate) {
            cancellationToken.ThrowIfCancellationRequested();
            int active = this._active.GetValueOrDefault(key);
            if(active >= this._permitsPerKey || (active == 0 && this._active.Count >= this._maxActiveKeys)) {
                decision = active == 0
                    ? RateLimitDecision.Denied(RateLimitRejectionReason.PartitionLimitReached)
                    : RateLimitDecision.Denied(RateLimitRejectionReason.ConcurrencyLimitReached, remaining: 0);
                lease = null;
                return false;
            }

            decision = RateLimitDecision.Allowed(this._permitsPerKey - active - 1);
            lease = new Lease(this, key);
            this._active[key] = active + 1;
            return true;
        }
    }

    private void Release(string key) {
        lock(this._gate) {
            int remaining = this._active[key] - 1;
            if(remaining == 0) {
                this._active.Remove(key);
            }
            else {
                this._active[key] = remaining;
            }
        }
    }

    /// <summary>A live concurrency slot. Dispose once the underlying operation actually stops.</summary>
    public sealed class Lease : IConcurrencyPermit {
        private LocalConcurrencyLimiter? _owner;
        private readonly string _key;

        internal Lease(LocalConcurrencyLimiter owner, string key) {
            this._owner = owner;
            this._key = key;
        }

        /// <summary>Returns the slot. Repeated or concurrent disposal has no further effect.</summary>
        public void Dispose() {
            Interlocked.Exchange(ref this._owner, null)?.Release(this._key);
        }
    }
}
