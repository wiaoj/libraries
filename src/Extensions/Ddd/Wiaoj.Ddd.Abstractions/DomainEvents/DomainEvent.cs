using System.Diagnostics.CodeAnalysis;
using Wiaoj.Ddd.Exceptions;
using Wiaoj.Ddd.ValueObjects;

namespace Wiaoj.Ddd.DomainEvents; 
/// <summary>A base event that records the occurrence time and uses it to create a version 7 GUID.</summary>
public abstract record DomainEvent : IDomainEvent {
    /// <summary>Gets the version 7 identifier created for this occurrence.</summary>
    public Guid Id { get; }
    /// <summary>Gets the timestamp supplied when the event was created.</summary>
    public DateTimeOffset OccurredAt { get; }

    /// <summary>Creates an event timestamped with the current UTC time.</summary>
    protected DomainEvent() : this(TimeProvider.System.GetUtcNow()) { }
    /// <summary>Creates an event with an explicit occurrence time.</summary>
    protected DomainEvent(DateTimeOffset occurredAt) {
        Id = Guid.CreateVersion7(occurredAt);
        OccurredAt = occurredAt;
    }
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