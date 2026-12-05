using Microsoft.Extensions.DependencyInjection;

namespace Wiaoj.Serialization.DependencyInjection;

/// <summary>Exposes the service collection used by the serialization builder.</summary>
public interface IServiceCollectionAccessor {
    /// <summary>Gets the collection for registering serialization dependencies.</summary>
    IServiceCollection Services { get; }
}