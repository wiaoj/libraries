using Wiaoj.Ddd.DomainEvents;
using Wiaoj.Ddd.EntityFrameworkCore.Outbox;

namespace Wiaoj.Ddd.EntityFrameworkCore.Tests.Integration.Fixtures;

[DomainEventAlias("invoices.retry.v1")]
public sealed record InvoiceRetryEvent(Guid Id, long InvoiceId, DateTimeOffset OccurredAt, bool Child) : IDomainEvent;

public sealed class PreCommitRetryGate(bool failOnChild, CancellationTokenSource? cancel) {
    public Invoice? Invoice { get; set; }
    public bool FailedOnce { get; private set; }

    public ValueTask Handle(InvoiceRetryEvent evt, CancellationToken ct) {
        if(!this.FailedOnce && evt.Child == failOnChild) {
            this.FailedOnce = true;
            if(cancel is not null) {
                cancel.Cancel();
                ct.ThrowIfCancellationRequested();
            }
            return ValueTask.FromException(new InvalidOperationException("Controlled pre-commit failure."));
        }

        if(!evt.Child) {
            this.Invoice!.RaiseRetryEvent(evt.OccurredAt, child: true);
        }
        return ValueTask.CompletedTask;
    }
}

public sealed class RetryPreCommitHandler(PreCommitRetryGate gate) : IPreDomainEventHandler<InvoiceRetryEvent> {
    public ValueTask Handle(InvoiceRetryEvent @event, CancellationToken cancellationToken = default) =>
        gate.Handle(@event, cancellationToken);
}

[DomainEventHandlerAlias("invoices.retry.post")]
public sealed class RetryPostCommitHandler(HandlerLog log) : IPostDomainEventHandler<InvoiceRetryEvent> {
    public ValueTask Handle(InvoiceRetryEvent @event, CancellationToken cancellationToken = default) {
        log.Record(@event.Child ? "retry-child" : "retry-root");
        return ValueTask.CompletedTask;
    }
}
