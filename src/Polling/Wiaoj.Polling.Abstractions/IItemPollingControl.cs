namespace Wiaoj.Polling;

/// <summary>In-memory cache control for item-mode pollers.</summary>
public interface IItemPollingControl {
    /// <summary>
    /// Evicts the in-memory copy of an item (deleted or updated record). When <paramref name="refresh"/> is
    /// <c>true</c>, also triggers an immediate window refresh from the backing store.
    /// </summary>
    void Invalidate(string name, object key, bool refresh = false);
}
