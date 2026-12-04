# Wiaoj.Ddd

Registers the in-process domain event dispatcher and provides DI helpers for
typed pre-commit and post-commit handlers. It builds on
[Wiaoj.Ddd.Abstractions](https://www.nuget.org/packages/Wiaoj.Ddd.Abstractions).

~~~csharp
services.AddDdd()
    .ScanDomainEventHandlers(ServiceLifetime.Scoped, typeof(Program).Assembly);
~~~

Use the callback when you want to group DDD registrations:

~~~csharp
services.AddDdd(ddd => {
    ddd.ScanDomainEventHandlers(ServiceLifetime.Scoped, typeof(Program).Assembly);
});
~~~

Both forms configure the same builder for the service collection.
The parameterless overload returns `IDddBuilder`; the callback overload returns
`IServiceCollection` so registration can continue on the host.

You can also register `IPreDomainEventHandler<T>` and
`IPostDomainEventHandler<T>` directly in DI. The dispatcher invokes handlers
when asked; this package alone does **not** hook EF saves, start a transaction,
schedule delivery or add a background worker.

For audit, persistence and background delivery, add
[Wiaoj.Ddd.EntityFrameworkCore](https://www.nuget.org/packages/Wiaoj.Ddd.EntityFrameworkCore).
For mapping domain events to messages published through Tyto, add
[Wiaoj.Ddd.Tyto](https://www.nuget.org/packages/Wiaoj.Ddd.Tyto).
See the [DDD family guide](https://github.com/wiaoj/libraries/tree/main/src/Extensions/Ddd)
for an example application and its transaction boundaries.
