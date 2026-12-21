using System.Collections.Concurrent;
using Wiaoj.RateLimiting.Diagnostics;

namespace Wiaoj.RateLimiting;

/// <summary>
/// Hard bound on retained sliding-window log identities for one policy.
/// </summary>
internal sealed class KeyCapacity(int maximum, string policyName) {
    private readonly Lock _creationGate = new();

    /// <summary>Gets the policy name reported in partition metrics.</summary>
    internal string PolicyName { get; } = policyName;

    /// <summary>Gets whether the dictionary already holds the maximum number of identities.</summary>
    internal bool IsFull(ConcurrentDictionary<string, KeyLog> state) => state.Count >= maximum;

    /// <summary>Returns the existing log or allocates one when capacity remains.</summary>
    /// <param name="state">Dictionary that owns the identities.</param>
    /// <param name="key">Partition identity.</param>
    /// <param name="cancellationToken">Cancels before allocation.</param>
    /// <returns>The log, or null when tracking is saturated.</returns>
    internal KeyLog? FindOrAllocate(ConcurrentDictionary<string, KeyLog> state, string key, CancellationToken cancellationToken) {
        if(state.TryGetValue(key, out KeyLog? log)) return log;
        lock(this._creationGate) {
            cancellationToken.ThrowIfCancellationRequested();
            if(state.TryGetValue(key, out log)) return log;
            // Only this path adds keys; the timer and Reset can only remove them. Count
            // reads dictionary stripe counts without visiting logs, and hits stay lock-free here.
            return this.IsFull(state) ? null : state.GetOrAdd(key, static _ => new KeyLog());
        }
    }
}
