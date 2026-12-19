namespace Wiaoj.DistributedCounter;

/// <summary>Optional factory capability for TTL-bound immediate keys that do not need factory retention.</summary>
/// <remarks>
/// Untracked handles are not included in factory-wide flush, reset or cache ownership.
/// Use a separate key namespace from tracked counters and reset an untracked key through its handle.
/// Every handle for the same resolved key and stable storage route represents the same backend value.
/// </remarks>
public interface IUntrackedImmediateCounterFactory {
    /// <summary>Creates a fresh, untracked handle using normal named immediate counter routing.</summary>
    /// <exception cref="InvalidOperationException">The named counter resolves to a buffered strategy.</exception>
    IDistributedCounter CreateUntrackedImmediate<TKey>(string name, TKey key) where TKey : notnull;
}
