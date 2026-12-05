using Wiaoj.Ddd.DomainEvents;

namespace Wiaoj.Ddd;

/// <summary>Exposes the last update timestamp of an object.</summary>
public interface IUpdatable {
    /// <summary>Gets the last recorded update timestamp, or null if none has been recorded.</summary>
    DateTimeOffset? UpdatedAt { get; }
    /// <summary>Records an update timestamp.</summary>
    void SetUpdatedAt(DateTimeOffset updatedAt);
}
/// <summary>Exposes soft-deletion operations without requiring physical removal.</summary>
public interface IDeletable {
    /// <summary>Gets whether the object is marked as deleted.</summary>
    bool IsDeleted { get; }
    /// <summary>Gets the deletion timestamp, or null when the object is not marked as deleted.</summary>
    DateTimeOffset? DeletedAt { get; }
    /// <summary>Marks the object as deleted.</summary>
    void Delete(DateTimeOffset deletedAt);
    /// <summary>Removes the object's deletion marker.</summary>
    void Restore();
}
/// <summary>Exposes the creation timestamp of an object.</summary>
public interface ICreatable {
    /// <summary>Gets the recorded creation timestamp.</summary>
    DateTimeOffset CreatedAt { get; }
    /// <summary>Records when the object was created.</summary>
    void SetCreatedAt(DateTimeOffset createdAt);
}
/// <summary>Combines lifecycle, pending event, and optimistic concurrency contracts for aggregates.</summary>
public interface IAggregate : ICreatable, IUpdatable, IDeletable, IHasDomainEvent, IConcurrencySafe;