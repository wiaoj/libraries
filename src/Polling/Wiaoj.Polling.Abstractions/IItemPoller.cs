namespace Wiaoj.Polling;

/// <summary>
/// Class-based item poller contract. Registered as Scoped so it can inject scoped dependencies such as <c>DbContext</c>.
/// Fetch/NextDue execute in one scope while Claim/Handle/Reschedule share a per-item scope.
/// </summary>
public interface IItemPoller<T> where T : class {
    /// <summary>Returns the item's due timestamp without requiring a DI scope.</summary>
    static abstract DateTimeOffset DueAt(T item);

    /// <summary>Returns the deduplication key (e.g., Id).</summary>
    static abstract object KeyOf(T item);

    /// <summary>Returns items due on or before <paramref name="until"/> ordered by due time. Reads only; must not claim.</summary>
    Task<List<T>> FetchAsync(DateTimeOffset until, int limit, CancellationToken ct);

    Task HandleAsync(T item, CancellationToken ct);
}

/// <summary>Optional: atomically claims the item when due. Returning <c>false</c> skips the item.</summary>
public interface IClaimsItems<T> where T : class {
    Task<bool> ClaimAsync(T item, CancellationToken ct);
}

/// <summary>Optional: returns a durably recorded next occurrence as a speculative buffering hint.</summary>
public interface IReschedulesItems<T> where T : class {
    Task<T?> RescheduleAsync(T item, CancellationToken ct);
}

/// <summary>Optional: returns the earliest due timestamp (<c>SELECT MIN(...)</c>) to skip unnecessary fetches when idle.</summary>
public interface IHasNextDue {
    Task<DateTimeOffset?> NextDueAsync(CancellationToken ct);
}