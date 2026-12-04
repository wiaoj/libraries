# Wiaoj.Ddd.EntityFrameworkCore

Opt-in EF audit and domain-event interceptors, a transactional outbox, and
a background outbox processor. Generic repositories and a package-level Unit
of Work are not required.

## Setup

1. Register typed domain handlers, then call `services.AddDdd(ddd =>
   ddd.AddEntityFrameworkCore<MyDbContext>())`. System.Text.Json is the default.
2. In `OnModelCreating`, call `modelBuilder.ApplyDddOutbox()` and apply an EF
   migration for that model.
3. Attach the interceptors to the options of this context. Registration by itself
   does not attach them, including when you use pooling.

~~~csharp
using Microsoft.EntityFrameworkCore;
using Wiaoj.Ddd;

void ConfigureDb(IServiceProvider sp, DbContextOptionsBuilder options) =>
    options.UseSqlite(connectionString).UseDddInterceptors<MyDbContext>(sp);

// Choose exactly one application registration:
services.AddDbContext<MyDbContext>(ConfigureDb);
// services.AddDbContextPool<MyDbContext>(ConfigureDb);
// services.AddDbContextFactory<MyDbContext>(ConfigureDb);
// services.AddPooledDbContextFactory<MyDbContext>(ConfigureDb);
~~~

A caller-created context needs the same options hook. There must also be a
registered scoped context or `IDbContextFactory<MyDbContext>` for the worker
unless you call `DisableOutboxProcessor()`. The worker prefers a scoped
registration when both are available, and disposes any context it creates
through the factory. Do not share one singleton `DbContext` across operations.

## Save and delivery behavior

- Call `SaveChangesAsync()` for audit, pre-commit dispatch and atomic persistence
  of entity changes plus outbox rows. Synchronous saves bypass these hooks.
- A pre-commit failure or cancellation invalidates the current context lease for
  further saves. Roll back an explicit transaction you own, dispose the scope,
  and reapply the command in a fresh context. A different lease of a pooled
  object is usable again.
- One row is written per event and post-commit handler. Use stable
  `DomainEventAlias` and `DomainEventHandlerAlias` attributes, make handlers
  safe to repeat, and monitor retries and dead letters.
- SQLite, PostgreSQL and SQL Server have provider-specific claims. The six
  registration modes, including factory-only and manual creation, are
  exercised end-to-end against SQLite. This is not an all-provider integration
  test.

The [DDD family guide](https://github.com/wiaoj/libraries/tree/main/src/Extensions/Ddd)
has the complete SQLite example and migration notes for former repository and
Unit of Work consumers.
