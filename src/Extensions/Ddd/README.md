# Wiaoj.Ddd

Domain building blocks, typed event dispatch and optional EF Core and Tyto integration.
The domain packages do not require EF Core, a repository abstraction or a Unit of Work.

| Package | Use it for |
| --- | --- |
| [Wiaoj.Ddd.Abstractions](Wiaoj.Ddd.Abstractions/README.md) | Aggregates, typed IDs, domain events, audit contracts and event-handler interfaces. |
| [Wiaoj.Ddd](Wiaoj.Ddd/README.md) | The DI builder and in-process event dispatcher. |
| [Wiaoj.Ddd.EntityFrameworkCore](Wiaoj.Ddd.EntityFrameworkCore/README.md) | Audit and domain-event interceptors, the transactional outbox, and the processor. |
| [Wiaoj.Ddd.Tyto](Wiaoj.Ddd.Tyto/README.md) | Mapping domain events to Tyto integration events for publication. |

## Quick start: EF Core and SQLite

Install the EF integration and a provider compatible with the EF Core version you use.

~~~bash
dotnet add package Wiaoj.Ddd.EntityFrameworkCore
dotnet add package Microsoft.EntityFrameworkCore.Sqlite
~~~

Define an aggregate, a durable event alias and its handlers.

~~~csharp
using Microsoft.Extensions.Logging;
using Wiaoj.Ddd;
using Wiaoj.Ddd.DomainEvents;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;
using Wiaoj.Ddd.ValueObjects;

public readonly record struct InvoiceId(long Value) : IId;

[DomainEventAlias("billing.invoice-issued.v1")]
public sealed record InvoiceIssued(Guid Id, long InvoiceId, DateTimeOffset OccurredAt) : IDomainEvent;

public sealed class Invoice : Aggregate<InvoiceId> {
    private Invoice() { }

    public Invoice(InvoiceId id) : base(id) { }

    public void Issue(DateTimeOffset now) =>
        RaiseDomainEvent(new InvoiceIssued(Guid.CreateVersion7(now), this.Id.Value, now));
}

public sealed class CheckInvoice : IPreDomainEventHandler<InvoiceIssued> {
    public ValueTask Handle(InvoiceIssued evt, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if(evt.InvoiceId <= 0) {
            throw new InvalidOperationException("An invoice ID must be positive.");
        }

        return ValueTask.CompletedTask;
    }
}

[DomainEventHandlerAlias("billing.invoice-issued.log")]
public sealed class LogInvoice(ILogger<LogInvoice> logger) : IPostDomainEventHandler<InvoiceIssued> {
    public ValueTask Handle(InvoiceIssued evt, CancellationToken cancellationToken) {
        logger.LogInformation("Invoice {InvoiceId} issued", evt.InvoiceId);
        return ValueTask.CompletedTask;
    }
}
~~~

Map the aggregate and outbox together.

~~~csharp
using Microsoft.EntityFrameworkCore;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;

public sealed class BillingDbContext(DbContextOptions<BillingDbContext> options) : DbContext(options) {
    public DbSet<Invoice> Invoices => Set<Invoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) {
        modelBuilder.Entity<Invoice>(invoice => {
            invoice.HasKey(x => x.Id);
            invoice.Property(x => x.Id).HasConversion(x => x.Value, x => new InvoiceId(x));
            invoice.Ignore(x => x.DomainEvents);
            invoice.Ignore(x => x.Version);
        });
        modelBuilder.ApplyDddOutbox();
    }
}
~~~

Register the services and **attach** the interceptors. System.Text.Json is the
default serializer; explicit registration of the two handlers is enough.

~~~csharp
using Microsoft.EntityFrameworkCore;
using Wiaoj.Ddd;
using Wiaoj.Ddd.DomainEvents;

var builder = WebApplication.CreateBuilder(args);
var services = builder.Services;

services.AddScoped<IPreDomainEventHandler<InvoiceIssued>, CheckInvoice>();
services.AddScoped<IPostDomainEventHandler<InvoiceIssued>, LogInvoice>();
services.AddDdd(ddd => ddd.AddEntityFrameworkCore<BillingDbContext>(ef => ef.ConfigureOutbox(outbox => {
    outbox.BatchSize = 50;
    outbox.PollingInterval = TimeSpan.FromSeconds(2);
    outbox.InitialDelay = TimeSpan.Zero; // Poll right away in this example.
})));

services.AddDbContext<BillingDbContext>((sp, options) =>
    options.UseSqlite("Data Source=billing.db").UseDddInterceptors<BillingDbContext>(sp));

var app = builder.Build();

app.MapPost("/invoices/{id:long}", async (long id, BillingDbContext db, CancellationToken ct) => {
    var invoice = new Invoice(new InvoiceId(id));
    invoice.Issue(DateTimeOffset.UtcNow);
    db.Invoices.Add(invoice);
    await db.SaveChangesAsync(ct);
    return Results.Created($"/invoices/{id}", new { id });
});

app.Run();
~~~

Apply EF migrations for the aggregate and outbox tables before starting the app.
For the configuration of pooled and factory contexts, see the
[EF integration guide](Wiaoj.Ddd.EntityFrameworkCore/README.md).

## 🏗️ Architecture & Concepts

### The Transactional Outbox
When you call `SaveChangesAsync()`:
1.  **AuditInterceptor:** Updates `CreatedAt` / `UpdatedAt` timestamps automatically.
2.  **DomainEventDispatcherInterceptor:**
    *   Detects aggregates with pending events.
    *   Executes `IPreDomainEventHandler`s immediately.
    *   Serializes events and saves them to the `OutboxMessage` table within the **same transaction**.
3.  **Commit:** The Aggregate changes and the Outbox messages are committed atomically.
4.  **Background Processor:** The `OutboxProcessor` background service claims a batch, deserializes each event, and runs the one `IPostDomainEventHandler` its row names.

### One row per (event, handler)

An event with five post-commit handlers writes five rows, not one. Each is claimed, retried and dead-lettered on its own.

This is what confines a failure to the handler that failed. With a single row per event, a handler that throws sends the *whole* event back to the queue, so the four handlers that already succeeded run again on every retry — which silently requires every handler to be idempotent, whether or not anyone wrote that down.

The trade-off worth knowing: the handler set is read when the row is written. A handler introduced by a later deployment does not retroactively gain rows for events already enqueued. Historical delivery to a newly added handler is a replay; do it deliberately rather than assuming registration backfills the queue.

### Aliases, not type names

Rows outlive refactors, so both the event and the handler are named by a stable alias rather than a CLR type name:

```csharp
[DomainEventAlias("orders.created.v1")]
public sealed record OrderCreated(...) : IDomainEvent;

[DomainEventHandlerAlias("orders.notify-customer")]
public sealed class NotifyCustomer : IPostDomainEventHandler<OrderCreated> { ... }
```

The fallback is a compact type name built from the namespace, type and generic arguments, without assembly or version data. Moving a type to another namespace can still orphan queued rows. Give durable event and handler contracts explicit aliases and keep them resolvable for as long as older rows can remain queued.

### Retry, backoff and dead-letter

A failed row is retried after an exponential backoff (`NextAttemptAtTicks`), and once its attempts run out it is **dead-lettered** — an explicit terminal state carrying the last error.

That last part matters: a row whose retries are exhausted must not simply stop matching the claim predicate and vanish. `DeadLetteredAtTicks` is queryable, alertable, and tells you the difference between "done" and "given up on":

```csharp
var stuck = await db.Set<OutboxMessage>()
    .Where(m => m.DeadLetteredAtTicks != null)
    .ToListAsync();
```

An event type or handler that no longer resolves is dead-lettered immediately rather than retried — no number of attempts brings back a deleted handler.

### Claiming, and why it is the one query written per provider

Everything the outbox does is LINQ except the claim, which is written by hand for each provider:

| Provider | Claim |
| --- | --- |
| PostgreSQL | `FOR UPDATE SKIP LOCKED` + `RETURNING *` |
| SQL Server | `ROWLOCK, UPDLOCK, READPAST` + `OUTPUT INSERTED.*` |
| SQLite | subquery + `RETURNING *` |
| In-memory | in-process claim (test provider) |
| anything else | fails loudly |

`ExecuteUpdate` emits a plain `UPDATE`: there is no way to ask for skip-locked semantics, so concurrent processors either block on each other's row locks or claim overlapping candidate sets and lose the update. It also cannot return what it updated, which costs a second round trip to read back the rows just claimed. Both are avoided by writing that one statement per dialect.

An unrecognised provider throws rather than falling back to a non-atomic claim. A silent fallback would appear to work and would hand the same row to several processors under load, surfacing as duplicated side effects far from the cause.

### Naming conventions

Every identifier the claim statement writes — the table, the schema and each column — is read from the EF model, so a context using a naming convention works unchanged:

```csharp
optionsBuilder.UseNpgsql(cs).UseSnakeCaseNamingConvention();
```

The one thing the library cannot write for you is the partial-index filter, because raw SQL has to name columns rather than properties. `PendingIndexFilter` is therefore null by default; set it if you want one, spelled the way your own model maps:

```csharp
outbox.PendingIndexFilter = "\"processed_at_ticks\" IS NULL AND \"dead_lettered_at_ticks\" IS NULL";
```

### Timestamps

Timestamps are stored as UTC ticks rather than `DateTimeOffset`, because the claim query does nothing but order and compare on them and not every provider can translate that on a `DateTimeOffset` column — SQLite refuses both. Integers work everywhere and index more cheaply.

### Serialization flexibility
Unlike other libraries that force a specific JSON library, **Wiaoj.Ddd** leverages `Wiaoj.Serialization`. You can store your outbox payloads using:
*   `System.Text.Json` (Default recommendation)
*   `MessagePack` (For smaller payload size)
*   `MongoDB.Bson`
*   `YamlDotNet`

### DbContext Registration Modes

Register DDD services once with `AddEntityFrameworkCore<TContext>()`, apply the outbox
model via `ApplyDddOutbox()`, and explicitly attach the audit and outbox interceptors
with `UseDddInterceptors<TContext>(services)` when building every context's options.
Registering the DDD services without that options hook does not install the interceptors.

| Application mode | Who owns the application context? |
| --- | --- |
| `AddDbContext` | The application's scope. |
| `AddDbContextPool` | The scope borrows one instance and returns it to the pool. |
| `AddDbContextFactory` / `AddPooledDbContextFactory` | The caller disposes a context it explicitly obtains from the factory. |
| Only `IDbContextFactory<TContext>` is registered | The caller and worker each create and dispose their own context. |
| Caller-created `DbContext` | The caller attaches interceptors and disposes the context. |

The outbox worker opens its own scope per batch. It prefers a registered scoped
`TContext`, so an application-configured scoped adapter is not bypassed. Otherwise,
it creates and disposes a context through `IDbContextFactory<TContext>`. An application
that exclusively constructs contexts itself must still provide a scoped registration
or a factory for the worker, or disable the worker and process the outbox elsewhere.

A context is never a singleton shared by operations. With pooling, one physical
instance can serve successive independent leases; do not keep tenant or request
state in the instance across leases.

The integration suite exercises these six modes against real SQLite: audit, pre-commit
dispatch, rollback, durable outbox and worker processing. Pooling tests check that
the same physical object can be reused without carrying the failed lease forward.
The matrix does not substitute for testing a different database provider.

#### Migration from generic repositories and unit of work

The generic repository contracts, `EfcoreRepository`, `IUnitOfWork`, and their
registration helpers have been removed. Application commands can take their own
`DbContext` and call `SaveChangesAsync`, or define business-specific repository
interfaces locally. DDD aggregates, event handlers, auditing, and the outbox do not
require either abstraction. Pre-commit handlers must not resolve an unrelated
context for the caller's transaction, commit recursively, or dispose the context
that is already saving.

### Retrying after a pre-commit failure

A failure or cancellation in the EF pre-commit domain event pipeline invalidates that
DbContext lease for further saves. The first save still throws the original error.
The dispatcher rejects any subsequent save on that lease rather than allowing cleared
event queues or partially changed tracked objects to persist without their outbox rows.

If you own an explicit database transaction, roll it back and dispose it yourself. Dispose
the failed context/scope, then reload state and reapply the command in a fresh scope and
context. A new checkout from the pool is a fresh lease, even if EF reuses the same object.
Pre-commit handlers may run again after the command is replayed. Keep them free of
external side effects. Post-commit handlers should be idempotent: a crash after a handler
acts but before its acknowledgement is saved can repeat that handler.

### ⚠️ Known Limitations

*   **Provider coverage.** PostgreSQL, SQL Server and SQLite have hand-written claim statements; the in-memory provider has a test-grade one. Any other provider throws on the first claim rather than guessing. PostgreSQL and SQL Server are covered by tests that pin the shape of their SQL — skip-locked semantics, single statement, parameters bound rather than interpolated — but are not executed against a live server here.
*   **Fan-out is fixed at enqueue time.** See *One row per (event, handler)* above.
*   **Use `SaveChangesAsync()` for DDD hooks.** Synchronous saves do not audit, dispatch or enqueue. An already invalidated context lease rejects both sync and async saves.

## 📄 License

Licensed under the MIT License.