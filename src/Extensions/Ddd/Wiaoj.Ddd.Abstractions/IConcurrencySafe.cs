using Wiaoj.Ddd.ValueObjects;

namespace Wiaoj.Ddd;
/// <summary>
/// Marks an aggregate root as concurrency-safe using Optimistic Concurrency Control.
/// </summary>
public interface IConcurrencySafe {
    /// <summary>
    /// The version token from the database.
    /// </summary>
    RowVersion Version { get; }
}
