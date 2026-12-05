using Wiaoj.Ddd.DomainEvents;

namespace Wiaoj.Ddd; 
/// <summary>Dispatches a domain event to handlers in the appropriate commit phase.</summary>
public interface IDomainEventDispatcher {
    /// <summary>Dispatches an event to its pre-commit handlers.</summary>
    ValueTask DispatchPreCommitAsync<TDomainEvent>(TDomainEvent @event, CancellationToken cancellationToken = default) 
        where TDomainEvent : IDomainEvent;
    /// <summary>Dispatches an event to its post-commit handlers.</summary>
    ValueTask DispatchPostCommitAsync<TDomainEvent>(TDomainEvent @event, CancellationToken cancellationToken = default) 
        where TDomainEvent : IDomainEvent;
}

/// <summary>
/// Veritabanı işlemi (transaction) commit edilmeden HEMEN ÖNCE çalıştırılacak event handler'ları tanımlar.
/// Bu handler'lar ana işlemle aynı transaction'a dahildir. Bir hata oluşması durumunda tüm işlem geri alınır.
/// </summary>
public interface IPreDomainEventHandler<in TDomainEvent> where TDomainEvent : IDomainEvent {
    /// <summary>Handles the event before the enclosing operation commits.</summary>
    ValueTask Handle(TDomainEvent @event, CancellationToken cancellationToken = default);
}

/// <summary>
/// Veritabanı işlemi (transaction) başarıyla commit edildikten HEMEN SONRA çalıştırılacak event handler'ları tanımlar.
/// Bu handler'lar ana transaction'ın dışındadır ve yan etkiler (örn: bildirim gönderme, mesaj kuyruğuna yazma) için kullanılır.
/// </summary>
public interface IPostDomainEventHandler<in TDomainEvent> where TDomainEvent : IDomainEvent {
    /// <summary>Handles the event after the originating operation commits.</summary>
    ValueTask Handle(TDomainEvent @event, CancellationToken cancellationToken = default);
}