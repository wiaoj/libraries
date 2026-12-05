using Wiaoj.Ddd.DomainEvents;

namespace Wiaoj.Ddd;

/// <summary>Maps a domain event to an integration event that can be published outside the domain.</summary>
public interface IIntegrationEventMapper<in TDomainEvent, out TIntegrationEvent> : IIntegrationEventMapper
    where TDomainEvent : IDomainEvent
    where TIntegrationEvent : class {
    /// <summary>Creates the integration event corresponding to a domain event.</summary>
    TIntegrationEvent Map(TDomainEvent domainEvent);
}

/// <summary>Marks an integration event mapper for discovery without its generic type arguments.</summary>
public interface IIntegrationEventMapper;