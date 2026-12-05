using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Ddd.DomainEvents;

namespace Wiaoj.Ddd;
/// <summary>Configures the dependency injection registrations for the DDD event pipeline.</summary>
public interface IDddBuilder {
    /// <summary>Gets the service collection that holds the DDD registrations.</summary>
    IServiceCollection Services { get; }

    /// <summary>Registers a handler for the pre-commit phase.</summary>
    IDddBuilder AddPreDomainEventHandler<TDomainEvent, THandler>(ServiceLifetime serviceLifetime)
        where TDomainEvent : IDomainEvent
        where THandler : class, IPreDomainEventHandler<TDomainEvent>;

    /// <summary>Registers a handler for the post-commit phase.</summary>
    IDddBuilder AddPostDomainEventHandler<TDomainEvent, THandler>(ServiceLifetime serviceLifetime)
        where TDomainEvent : IDomainEvent
        where THandler : class, IPostDomainEventHandler<TDomainEvent>;
}