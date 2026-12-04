# Wiaoj.Ddd.Tyto

An optional adapter from domain events to Tyto messages. Configure Tyto in your
application. An `IIntegrationEventMapper<TDomainEvent, TIntegrationEvent>`
converts one domain event to a Tyto `IEvent`, and the adapter registers a
post-commit handler that publishes it through `IBus`.

~~~csharp
using Microsoft.Extensions.DependencyInjection;
using Wiaoj.Ddd;

// Explicit mapper registration:
services.AddDdd().AddTytoIntegrationMapper<InvoiceIssuedMapper>();

// Or scan the assembly containing a known mapper:
// services.AddDdd().AddTytoIntegration<InvoiceIssuedMapper>();
~~~

The mapper is an application type. The adapter does not install an EF outbox
or start Tyto on its own. When used with
[Wiaoj.Ddd.EntityFrameworkCore](https://www.nuget.org/packages/Wiaoj.Ddd.EntityFrameworkCore),
publication runs from the persisted post-commit row; a retry can publish again
if a prior attempt did not finish recording its acknowledgement. Use stable
message identities where consumers need deduplication.
