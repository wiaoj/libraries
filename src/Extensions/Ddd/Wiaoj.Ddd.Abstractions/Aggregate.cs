using Wiaoj.Ddd.DomainEvents;
using Wiaoj.Ddd.Exceptions;
using Wiaoj.Ddd.ValueObjects;

namespace Wiaoj.Ddd; 
/// <summary>An entity that tracks lifecycle timestamps, pending domain events and a concurrency version.</summary>
public abstract class Aggregate<TId> : Entity<TId>, IAggregate where TId : notnull, IId {
    /// <summary>Gets or sets the creation timestamp; the default value means it has not been assigned.</summary>
    public DateTimeOffset CreatedAt { get; protected set; }
    /// <summary>Gets or sets the last update timestamp, or null if none has been recorded.</summary>
    public DateTimeOffset? UpdatedAt { get; protected set; }
    /// <summary>Gets or sets the soft-deletion timestamp, or null while the aggregate is active.</summary>
    public DateTimeOffset? DeletedAt { get; protected set; }
    /// <summary>Gets whether a soft-deletion timestamp is present.</summary>
    public virtual bool IsDeleted => this.DeletedAt.HasValue;

    /// <summary>Stores pending domain events in the order they were raised.</summary>
    protected readonly List<IDomainEvent> domainEvents = [];
    /// <summary>Gets a read-only view of the pending events in raise order. The view reflects later changes.</summary>
    public IReadOnlyList<IDomainEvent> DomainEvents => this.domainEvents.AsReadOnly();

    /// <summary>Gets or sets the optimistic concurrency version read from persistence.</summary>
    public RowVersion Version { get; protected set; }

    /// <summary>Allows a derived type to assign the aggregate identity after construction.</summary>
    protected Aggregate() { }
    /// <summary>Creates an aggregate with the supplied non-default identity.</summary>
    protected Aggregate(TId id) : base(id) { }

    /// <summary>Marks the aggregate as deleted without removing it from storage.</summary>
    public virtual void Delete(DateTimeOffset deletedAt) {
        Preca.ThrowIf<EntityAlreadyDeletedException>(this.IsDeleted);
        this.DeletedAt = deletedAt;
    }

    /// <summary>Clears the soft-deletion timestamp if the aggregate is marked as deleted.</summary>
    public virtual void Restore() {
        Preca.ThrowIfFalse<EntityNotDeletedException>(this.IsDeleted);
        this.DeletedAt = null;
    }

    /// <summary>Records the creation timestamp if one has not been set.</summary>
    public virtual void SetCreatedAt(DateTimeOffset createdAt) {
        Preca.ThrowIf<CreatedAtAlreadySetException>(this.CreatedAt != default);
        this.CreatedAt = createdAt;
    }

    /// <summary>Records the supplied update timestamp.</summary>
    public virtual void SetUpdatedAt(DateTimeOffset updatedAt) {
        Preca.ThrowIfDefault(updatedAt);
        this.UpdatedAt = updatedAt;
    }
      
    /// <summary>Appends an event to the pending list without dispatching it.</summary>
    public virtual void RaiseDomainEvent<TEvent>(TEvent @event) where TEvent : IDomainEvent {
        Preca.ThrowIfNull(@event);
        this.domainEvents.Add(@event);
    }

    /// <summary>Removes all pending events from the aggregate.</summary>
    public virtual void ClearDomainEvents() {
        this.domainEvents.Clear();
    }
}

//public abstract class Entity<TId> where TId : class, IId {
//    public TId Id { get; private set; }

//#pragma warning disable CS8618
//    protected Entity() { }
//#pragma warning restore CS8618

//    protected Entity(TId id) {
//        this.Id = Preca.Extensions.ThrowIfNull(id);
//    }

//    public override bool Equals(object? obj) {
//        if(obj is not Entity<TId> other)
//            return false;

//        if(ReferenceEquals(this, other))
//            return true;

//        return this.Id != default && other.Id != default && this.Id.Equals(other.Id);
//    }

//    public override int GetHashCode() => HashCode.Combine(GetType(), this.Id);
//}

/// <summary>An entity whose equality is based on its concrete type and identifier.</summary>
public abstract class Entity<TId> : IEquatable<Entity<TId>> where TId : notnull {
    /// <summary>Gets or sets the identity used when comparing this entity with another.</summary>
    public TId Id { get; protected set; }

#pragma warning disable CS8618
    /// <summary>Allows a derived type to assign the entity identity after construction.</summary>
    protected Entity() { }
#pragma warning restore CS8618

    /// <summary>Creates an entity with the supplied non-default identity.</summary>
    protected Entity(TId id) {
        if(id.Equals(default(TId))) {
            throw new ArgumentException("Id cannot be default", nameof(id));
        }

        this.Id = id;
    }

    /// <summary>Checks for the same instance or the same concrete type and identifier.</summary>
    public virtual bool Equals(Entity<TId>? other) {
        if(other is null) {
            return false;
        }

        if(ReferenceEquals(this, other)) {
            return true;
        }

        if(GetType() != other.GetType()) {
            return false;
        }

        return EqualityComparer<TId>.Default.Equals(this.Id, other.Id);
    }

    /// <summary>Compares an object with this entity using its entity identity.</summary>
    public override bool Equals(object? obj) {
        return Equals(obj as Entity<TId>);
    }

    /// <summary>Returns a hash code based on the concrete type and identifier.</summary>
    public override int GetHashCode() {
        return HashCode.Combine(GetType(), this.Id);
    }

    /// <summary>Checks whether two references identify equal entities, treating two null references as equal.</summary>
    public static bool operator ==(Entity<TId>? left, Entity<TId>? right) {
        if(left is null && right is null) {
            return true;
        }

        if(left is null || right is null) {
            return false;
        }

        return left.Equals(right);
    }

    /// <summary>Checks whether two references do not identify equal entities.</summary>
    public static bool operator !=(Entity<TId>? left, Entity<TId>? right) {
        return !(left == right);
    }
}
