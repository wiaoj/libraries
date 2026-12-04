# Wiaoj.Ddd.Abstractions

Domain contracts without an EF Core dependency. Reference this package from
domain models or projects that publish and handle domain events. It does not
register services, persist events, or provide generic repositories.

- Model identity with `Entity<TId>` and `IId`; use `Aggregate<TId>` for
  an aggregate with a queue of domain events and audit state.
- Use `IDomainEvent` for typed domain facts. The `DomainEvent` base type
  provides an ID and occurrence time; a record implementing the interface
  directly can control how those values are constructed.
- Implement `IPreDomainEventHandler<T>` or `IPostDomainEventHandler<T>` to
  state when the integration should run your handler.

Use [Wiaoj.Ddd](https://www.nuget.org/packages/Wiaoj.Ddd) to register the
dispatcher. Add [Wiaoj.Ddd.EntityFrameworkCore](https://www.nuget.org/packages/Wiaoj.Ddd.EntityFrameworkCore)
when you need database-backed outbox delivery. A domain model does not need
to reference either integration package.
