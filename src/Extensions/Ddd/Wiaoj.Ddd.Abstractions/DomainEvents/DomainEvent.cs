using System.Diagnostics.CodeAnalysis;
using Wiaoj.Ddd.Exceptions;
using Wiaoj.Ddd.ValueObjects;

namespace Wiaoj.Ddd.DomainEvents; 
/// <summary>A base event that records the occurrence time and uses it to create a version 7 GUID.</summary>
public abstract record DomainEvent : IDomainEvent {
    private Guid _id;
    private DateTimeOffset _occurredAt;

    /// <summary>Gets the version 7 identifier created for this occurrence.</summary>
    public Guid Id => this._id;
    /// <summary>Gets the timestamp supplied when the event was created.</summary>
    public DateTimeOffset OccurredAt => this._occurredAt;

    /// <summary>Creates an event timestamped with the current UTC time.</summary>
    protected DomainEvent() : this(TimeProvider.System.GetUtcNow()) { }
    /// <summary>Creates an event with an explicit occurrence time.</summary>
    protected DomainEvent(DateTimeOffset occurredAt) {
        this._id = Guid.CreateVersion7(occurredAt);
        this._occurredAt = occurredAt;
    }

    internal void RestoreId(Guid id) => this._id = id;
    internal void RestoreOccurredAt(DateTimeOffset occurredAt) => this._occurredAt = occurredAt;
}


/// <summary>Identifies a domain event and exposes when it occurred.</summary>
public interface IDomainEvent {
    /// <summary>Gets the identifier for this event occurrence.</summary>
    Guid Id { get; }
    /// <summary>Gets the time at which the event occurred.</summary>
    DateTimeOffset OccurredAt { get; }
}
/// <summary>Exposes pending domain events for an object.</summary>
public interface IHasDomainEvent {
    /// <summary>Gets the events currently awaiting dispatch.</summary>
    IReadOnlyList<IDomainEvent> DomainEvents { get; }
    /// <summary>Records an event for subsequent dispatch.</summary>
    void RaiseDomainEvent<TEvent>(TEvent @event) where TEvent : IDomainEvent;
    /// <summary>Removes all pending domain events.</summary>
    void ClearDomainEvents();
} 