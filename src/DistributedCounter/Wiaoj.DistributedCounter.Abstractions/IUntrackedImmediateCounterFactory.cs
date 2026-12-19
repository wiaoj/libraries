namespace Wiaoj.DistributedCounter;

/// <summary>Optional factory capability for TTL-bound immediate keys that do not need factory retention.</summary>
/// <remarks>
/// Untracked handles are not included in factory-wide flush, reset or cache ownership.
/// Use a separate key namespace from tracked counters and reset an untracked key through its handle.
/// Every handle for the same resolved key on the factory's shared default storage represents the same backend value.
/// </remarks>
public interface IUntrackedImmediateCounterFactory {
    /// <summary>Creates a fresh, untracked handle using the factory's shared default storage.</summary>
    /// <exception cref="InvalidOperationException">The named counter is buffered or has a storage override.</exception>
    IDistributedCounter CreateUntrackedImmediate<TKey>(string name, TKey key) where TKey : notnull;
}
