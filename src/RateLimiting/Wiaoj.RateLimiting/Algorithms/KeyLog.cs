using System.Collections.Concurrent;
using Wiaoj.Primitives;

namespace Wiaoj.RateLimiting;

/// <summary>
/// The retained timestamp log for one partition identity.
/// </summary>
/// <remarks>
/// Admission and inspection take the same gate as retirement, so a retired holder can never admit
/// alongside the replacement the dictionary installed for the same key.
/// </remarks>
internal sealed class KeyLog {
    private readonly List<LogEntry> _entries = [];
    private readonly Lock _gate = new();
    private bool _retired;

    /// <summary>Charges one debit when the running total fits the limit.</summary>
    /// <param name="now">Current monotonic time.</param>
    /// <param name="windowStart">Oldest timestamp that still counts.</param>
    /// <param name="cost">Units to charge.</param>
    /// <param name="limit">Maximum cost within the window.</param>
    /// <param name="result">Allowed flag, total cost and oldest still-live entry.</param>
    /// <returns>False when this holder was retired and the caller must retry with the replacement.</returns>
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

    /// <summary>Reads the live cost without changing the log.</summary>
    /// <param name="windowStart">Oldest timestamp that still counts.</param>
    /// <param name="observation">Observed cost and oldest live entry.</param>
    /// <returns>False when this holder was retired and the caller must retry.</returns>
    public bool TryInspect(MonotonicTimestamp windowStart, out (long Cost, MonotonicTimestamp? Oldest) observation) {
        lock(this._gate) {
            observation = default;
            if(this._retired) return false;

            foreach(LogEntry entry in this._entries) {
                if(entry.Timestamp < windowStart) continue;
                observation.Cost += entry.Cost;
                if(observation.Oldest is null || entry.Timestamp < observation.Oldest)
                    observation.Oldest = entry.Timestamp;
            }
            return true;
        }
    }

    /// <summary>Removes this holder from the dictionary when nothing in it is still live.</summary>
    /// <param name="windowStart">Oldest timestamp that still counts.</param>
    /// <param name="state">Dictionary that owns the identity.</param>
    /// <param name="ownEntry">This holder's dictionary entry.</param>
    /// <returns>True when the identity was retired.</returns>
    public bool TryRetire(MonotonicTimestamp windowStart, ConcurrentDictionary<string, KeyLog> state,
        KeyValuePair<string, KeyLog> ownEntry) {
        lock(this._gate) {
            foreach(LogEntry entry in this._entries) {
                // Exactly on the boundary still counts, as it does on admission.
                if(!(entry.Timestamp < windowStart)) {
                    return false;
                }
            }

            // The dictionary cannot remove a replacement holder, and this holder cannot
            // admit after removal: an admission must first acquire this same gate.
            if(!state.TryRemove(ownEntry)) return false;
            this._retired = true;
            return true;
        }
    }
}
