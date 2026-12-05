using Wiaoj.Ddd.DomainEvents;

namespace Wiaoj.Ddd;
/// <summary>Provides helpers for raising events from the current state of an aggregate.</summary>
public static class AggregateExtensions {
    extension<TAggregate>(TAggregate aggregate) where TAggregate : IHasDomainEvent {
        /// <summary>Uses the factory to create an event from the current aggregate and adds it to the pending events.</summary>
        public void RaiseDomainEvent<TDomainEvent>(Func<TAggregate, TDomainEvent> factory) where TDomainEvent : IDomainEvent {
            aggregate.RaiseDomainEvent(factory(aggregate));
        }
    }
}