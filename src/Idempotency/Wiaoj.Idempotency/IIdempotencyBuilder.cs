using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Idempotency;

/// <summary>Allows integrations to register idempotency services without choosing a store by default.</summary>
public interface IIdempotencyBuilder {
    /// <summary>Gets the underlying collection used by provider and integration extensions.</summary>
    IServiceCollection Services { get; }
}
